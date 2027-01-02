using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace WanderingMerchant;

internal sealed record MapDisplay(MapCoord[] Stops, MapCoord? Current, int Remaining,
    HashSet<MapCoord> Reachable, MapCoord? Met, HashSet<MapCoord>? RequiresCrossing = null);

/// <summary>The merchant follows the floor count, never a path in the player's graph.</summary>
[HarmonyPatch(typeof(RunManager))]
internal static class Journey
{
    private static readonly ConditionalWeakTable<RunState, RunJourney> Journeys = new();

    private sealed class RunJourney(RunState run)
    {
        internal ActVisit? Visit;
        internal bool Defeated = HasPastVictory(run);
    }

    // MarkPreFinished restores the victory room itself. Later saves keep only
    // the native floor history. A loss also records turns, so require proof
    // that the player moved beyond the fight. The next floor's entry save
    // already has its coordinate, but not yet its history entry.
    private static bool HasPastVictory(RunState run)
    {
        var encounter = ModelDb.GetId<WanderingMerchantEncounter>();
        for (int act = 0; act < run.MapPointHistory.Count; act++)
        {
            var floors = run.MapPointHistory[act];
            for (int i = 0; i < floors.Count; i++)
            {
                if (act == run.CurrentActIndex && i + 1 == floors.Count && i + 1 >= run.VisitedMapCoords.Count)
                    break;
                if (floors[i] is { MapPointType: MapPointType.Shop, Rooms: [{ RoomType: RoomType.Shop },
                    { RoomType: RoomType.Monster, TurnsTaken: > 0, ModelId: var id }] } && id == encounter)
                    return true;
            }
        }
        return false;
    }

    private static RunJourney ForRun(RunState run) => Journeys.GetValue(run, static r => new RunJourney(r));

    internal static void MarkDefeated(RunState run)
    {
        var journey = ForRun(run);
        journey.Defeated = true;
        journey.Visit = null;
    }

    private sealed class ActVisit
    {
        internal readonly ActMap Map;
        internal readonly int Index;
        internal readonly string Seed;
        internal readonly MapCoord[] Stops;
        internal readonly StockState Stock = new();

        internal ActVisit(RunState run, ActMap map)
        {
            Map = map;
            Index = run.CurrentActIndex;
            Seed = PlanSeed(run);
            // SavedActMap loses the generated map's concrete type. The relic
            // records the act in which it replaced the map, even in later acts.
            bool restoredGoldenPath = map is SavedActMap && map.startMapPoints.Count == 1 &&
                run.Players[0].GetRelic<GoldenCompass>()?.GoldenPathAct == Index &&
                map.GetAllMapPoints().All(point => point.Children.Count <= 1);
            // A reroll can discard old coordinates. MerchantRoom.Exit records
            // even unpicked items, so the history survives a late map change.
            bool metBeforeReroll = (map is GoldenPathActMap || restoredGoldenPath) &&
                run.MapPointHistory.ElementAtOrDefault(Index)?.Any(entry => entry.MapPointType == MapPointType.Shop &&
                    entry.GetEntry(run.Players[0].NetId).BlitzMerchantChoices.Count > 0) == true;
            Stops = metBeforeReroll ? [] : RoutePlanner.Create(map, Seed, restoredGoldenPath).Stops;
        }

        // The game persists this ordered trail and clears it on act changes. Looking for
        // the first hit also retires every later crossing, even if nothing was bought.
        internal MapCoord? Meeting(IReadOnlyList<MapCoord> trail)
        {
            foreach (var coord in trail)
                if (Array.IndexOf(Stops, coord) >= 0) return coord;
            return null;
        }
    }

    internal static string PlanSeed(RunState run) => $"{ActSeed.Resolve(run)}/act/{run.CurrentActIndex + 1}";

    internal static bool Supports([NotNullWhen(true)] IRunState? run) =>
        run is { GameMode: GameMode.Standard or GameMode.Dread, Players.Count: 1 } &&
        RunManager.Instance.NetService?.Type == NetGameType.Singleplayer;

    private static ActVisit? Find(out RunState run)
    {
        run = RunManager.Instance.DebugOnlyGetState()!;
        if (!Supports(run) || run.Map is not { } map || map is NullActMap)
            return null;

        var journey = ForRun(run);
        if (journey.Defeated) return null;
        var visit = journey.Visit;
        if (visit == null || visit.Index != run.CurrentActIndex || visit.Map != map)
        {
            // Plan against the final map, including replacements by other mods.
            journey.Visit = visit = new ActVisit(run, map);
        }
        return visit.Stops.Length == 0 ? null : visit;
    }

    internal static MapDisplay? GetDisplay()
    {
        var visit = Find(out var run);
        if (visit == null) return null;
        var current = run.CurrentMapCoord;
        var met = visit.Meeting(run.VisitedMapCoords);
        if (met is { } stop)
            return new([stop], current, current == stop ? visit.Stock.Remaining : 0, [], stop);

        if (current?.row > visit.Stops[^1].row) return null;

        var point = run.CurrentMapPoint;
        var firstSteps = point == null ? null : MapTravel.GetTravelablePointsFrom(run, point).ToArray();
        var player = run.Players[0];
        int flights = player.IsActiveForHooks && player.GetRelic<WingedBoots>() is
            { HasBeenRemovedFromState: false, IsMelted: false, IsUsedUp: false } boots
            ? boots.DisplayAmount : 0;
        // Flight permits a crossing on every floor, even after the boots run out.
        if (run.Modifiers.Any(m => m is Flight)) flights = visit.Map.GetRowCount();

        var reachable = RoutePlanner.FirstMeetings(visit.Map, point?.coord, visit.Stops, flights, firstSteps);
        HashSet<MapCoord>? crossings = null;
        if (point != null && firstSteps != null && (flights > 0 || firstSteps.Any(next => !point.Children.Contains(next))))
        {
            // Compare against the same permitted first moves, excluding off-path jumps.
            var walking = RoutePlanner.FirstMeetings(visit.Map, point.coord, visit.Stops,
                firstSteps: firstSteps.Where(point.Children.Contains));
            crossings = reachable.Except(walking).ToHashSet();
        }
        return new(visit.Stops, current, visit.Stock.Remaining, reachable, null, crossings);
    }

    private static ActVisit? CurrentStop(MapPointType? expected = null)
    {
        var visit = Find(out var run);
        if (visit == null || run.CurrentMapPoint is not { } point ||
            point.PointType is not (MapPointType.Monster or MapPointType.Unknown) ||
            (expected != null && point.PointType != expected)) return null;
        return visit.Meeting(run.VisitedMapCoords) == point.coord ? visit : null;
    }

    internal static bool IsMerchantStop(MapPointType type) => CurrentStop(type) != null;

    // A mod loaded earlier can patch EnterMapCoord so the async wrapper's prefix
    // is bypassed. Change the state machine's own input before it rolls the room,
    // creates it and writes history. On resumption Shop is already ineligible.
    // Keep the map itself intact so a reload reproduces the same stops.
    [HarmonyPrefix, HarmonyPatch(nameof(RunManager.EnterMapPointInternal), MethodType.Async)]
    private static void OnArrival(ref MapPointType ___pointType, AbstractRoom? ___preFinishedRoom)
    {
        var resolved = ResolveEntry(___pointType, ___preFinishedRoom);
        if (resolved == ___pointType) return;
        ModLog.Info($"Replacing {___pointType} at {RunManager.Instance.DebugOnlyGetState()?.CurrentMapCoord} with travelling merchant.");
        ___pointType = resolved;
    }

    internal static MapPointType ResolveEntry(MapPointType pointType, AbstractRoom? preFinishedRoom)
    {
        if (preFinishedRoom != null || pointType is not (MapPointType.Monster or MapPointType.Unknown))
            return pointType;
        return IsMerchantStop(pointType) ? MapPointType.Shop : pointType;
    }

    // Real shops have a Shop node. Ordinary question rooms that roll a shop keep
    // mapPointType == Unknown. Neither case is a travelling merchant.
    [HarmonyPrefix, HarmonyPatch("CreateRoom")]
    private static bool CreateShop(RoomType roomType, MapPointType mapPointType, AbstractModel? model,
        ref AbstractRoom __result)
    {
        if (roomType != RoomType.Shop || mapPointType != MapPointType.Shop || model != null ||
            CurrentStop() is not { } visit) return true;

        __result = ShopView.Create(visit.Stock, visit.Seed);
        return false;
    }
}
