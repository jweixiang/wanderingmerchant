using System.Text.Json;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using WanderingMerchant;

internal static partial class Program
{
    // Follow real map edges and require exactly the requested stops, in order.
    private static MapCoord[] Itinerary(ActMap map, MapCoord[] stops, params MapCoord[] wanted)
    {
        List<MapCoord> path = [];
        HashSet<(MapCoord, int)> seen = [];
        bool Visit(MapPoint point, int hit)
        {
            var coord = point.coord;
            if (!seen.Add((coord, hit))) return false;
            if (stops.Contains(coord))
            {
                if (hit == wanted.Length || coord != wanted[hit]) return false;
                ++hit;
            }
            path.Add(coord);
            if (point == map.BossMapPoint ? hit == wanted.Length : point.Children.Any(p => Visit(p, hit)))
                return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }
        Check(Visit(map.StartingMapPoint, 0), $"Missing itinerary through {string.Join(", ", wanted)}");
        return path.ToArray();
    }

    private static T RoundTrip<T>(T value) where T : class
    {
        var options = JsonSerializationUtility.Options;
        return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, options), options)
            ?? throw new InvalidOperationException($"Empty {typeof(T).Name} after saving.");
    }

    private static RunState ReloadJourney(RunState previous)
    {
        var map = RoundTrip(SerializableActMap.FromActMap(previous.Map!));
        var trail = RoundTrip(previous.VisitedMapCoords.ToList());
        var run = CreateRun(previous.Rng.StringSeed, previous.AscensionLevel);
        run.CurrentActIndex = previous.CurrentActIndex;
        foreach (var coord in trail) run.AddVisitedMapCoord(coord);
        var manager = RunManager.Instance;
        manager.SavedMapsToLoad = new() { [run.CurrentActIndex] = map };
        manager.GenerateMap().GetAwaiter().GetResult();
        Check(run.Map is SavedActMap && MapSnapshot(run.Map) == MapSnapshot(previous.Map!)
            && run.Map.startMapPoints.Select(p => p.coord).ToHashSet()
                .SetEquals(previous.Map!.startMapPoints.Select(p => p.coord))
            && run.VisitedMapCoords.SequenceEqual(previous.VisitedMapCoords)
            && RoutePlanner.Create(run.Map, Journey.PlanSeed(run)).Stops.SequenceEqual(
                RoutePlanner.Create(previous.Map!, Journey.PlanSeed(previous)).Stops),
            "Saved map, trail or stops changed on reload.");
        return run;
    }

    private static void CheckJourney()
    {
        foreach (var (seed, count, connected) in new[] {
            ("14", 1, true), ("1", 2, true), ("2", 2, false), ("4", 3, false), ("12", 3, true), ("33", 3, true) })
        {
            var run = CreateRun(seed);
            RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
            var map = run.Map!;
            var stops = Journey.GetDisplay()!.Stops;
            Check(stops.Length == count, $"Seed {seed}: expected {count} stops.");
            foreach (var coord in Itinerary(map, stops))
            {
                run.AddVisitedMapCoord(coord);
                var type = run.CurrentMapPoint!.PointType;
                Check(Journey.ResolveEntry(type, null) == type, "Unmarked room replaced.");
            }
            Check(Journey.GetDisplay() == null, "Merchant lingered after bypassing all stops.");

            foreach (var target in stops)
            {
                run.ClearVisitedMapCoordsDebug();
                foreach (var coord in Itinerary(map, stops, target))
                {
                    run.AddVisitedMapCoord(coord);
                    if (coord == target) break;
                }
                var type = run.CurrentMapPoint!.PointType;
                Check(Journey.GetDisplay() is { Met: { } met, Stops.Length: 1, Reachable.Count: 0 } && met == target
                    && Journey.ResolveEntry(type, null) == MapPointType.Shop, "Missed independent first meeting.");
                var savedCombat = new CombatRoom(run.Act.PullNextEncounter(RoomType.Monster).ToMutable(), run);
                savedCombat.MarkPreFinished();
                Check(Journey.ResolveEntry(type, savedCombat) == type, "Replaced an existing combat reward snapshot.");
                foreach (var mode in new[] { GameMode.Blitz, GameMode.Daily, GameMode.Dread })
                {
                    Set(run, "<GameMode>k__BackingField", mode);
                    Check(Journey.GetDisplay() == null && Journey.ResolveEntry(type, null) == type, $"Unexpected shop in {mode}.");
                }
                Set(run, "<GameMode>k__BackingField", GameMode.Standard);
            }

            if (!connected) continue;
            run.ClearVisitedMapCoordsDebug();
            foreach (var coord in Itinerary(map, stops, stops))
            {
                run.AddVisitedMapCoord(coord);
                if (!stops.Contains(coord) && coord.row != stops[0].row + 1) continue;
                run = ReloadJourney(run);
                var original = run.CurrentMapPoint!.PointType;
                var expected = coord == stops[0] ? MapPointType.Shop : original;
                Check(Journey.GetDisplay() is { Met: { } met, Stops.Length: 1 } && met == stops[0] &&
                    Journey.ResolveEntry(original, null) == expected, "Later station reopened after save or skip.");
                if (coord != stops[0] && original == MapPointType.Unknown)
                    Check(CreateRoom(RunManager.Instance, RoomType.Shop, original, null).GetType() == typeof(MerchantRoom),
                        "A regular shop rolled in a cancelled question room was converted.");
            }
            run.CurrentActIndex = 1;
            RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
            run = ReloadJourney(run);
            Check(run.CurrentActIndex == 1 && run.VisitedMapCoords.Count == 0 && Journey.GetDisplay()?.Met == null,
                "Meeting leaked into the next act.");
        }
        Console.WriteLine("Journey: 1-3 stops, bypass, first hit, retired crossings, saved map/trail, act and mode guards");
    }
}
