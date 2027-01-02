using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Dread;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using WanderingMerchant;

internal static partial class Program
{
    // Mimic a map observer loaded before the merchant (e.g. RolltheSpire2).
    // Even empty hooks reproduce the missed replacement on 0.2.0. Installing
    // them after ModEntry.Initialize would not exercise that load order.
    private static void InstallEarlierTravelHook()
    {
        var observer = new HarmonyMethod(typeof(Program), nameof(ObserveTravel));
        new Harmony("wanderingmerchant.verify.earlier").Patch(
            AccessTools.Method(typeof(RunManager), nameof(RunManager.EnterMapCoord)),
            prefix: observer, postfix: observer);
    }

    private static void ObserveTravel() { }

    // Skip disk writes and event presentation (which needs Godot's localization).
    // The game still rolls and constructs the original room at cancelled crossings.
    private static bool SkipOfflineTask(ref Task __result)
    {
        __result = Task.CompletedTask;
        return false;
    }

    private static IEnumerable<CodeInstruction> SkipDebugAudio(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo { Name: "get_Instance", DeclaringType.Name: "NDebugAudioManager" })
            {
                instruction.opcode = OpCodes.Ldnull;
                instruction.operand = null;
            }
            yield return instruction;
        }
    }

    // Last check in the process: replaces the map-only fixtures with full native synchronizers.
    private static void CheckNativeMerchantTravel() => WithOfflineTestMode(() =>
    {
        var manager = RunManager.Instance;
        var offline = new Harmony("wanderingmerchant.verify.travel");
        try
        {
            offline.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveRun)),
                prefix: new HarmonyMethod(typeof(Program), nameof(SkipOfflineTask)));
            offline.Patch(AccessTools.Method(typeof(EventRoom), nameof(EventRoom.EnterInternal)),
                prefix: new HarmonyMethod(typeof(Program), nameof(SkipOfflineTask)));
            offline.Patch(AccessTools.Method(typeof(RunManager), nameof(RunManager.CleanUp)),
                transpiler: new HarmonyMethod(typeof(Program), nameof(SkipDebugAudio)));
            offline.Patch(AccessTools.AsyncMoveNext(AccessTools.Method(typeof(CardPileCmd), "DrawInternal")),
                transpiler: new HarmonyMethod(typeof(Program), nameof(SkipDebugAudio)));
            Set(manager, "<State>k__BackingField", null);
            var net = manager.NetService;
            HashSet<(GameMode, MapPointType)> covered = [];
            foreach (var (seed, mode, custom) in new[] {
                ("12", GameMode.Standard, false), ("33", GameMode.Standard, false),
                ("12", GameMode.Dread, false), ("12", GameMode.Dread, true) })
            for (int index = 0; index < 3; index++)
            {
                string? shelf = null;
                foreach (bool reload in new[] { false, true })
                {
                    var run = NewRun(seed, mode == GameMode.Dread ? 10 : 0,
                        custom ? [ModelDb.Modifier<Flight>().ToMutable()] : [], mode);
                    LocalContext.NetId = net.NetId;
                    manager.SetUpTest(run, net);
                    try
                    {
                        manager.GenerateRooms();
                        if (mode == GameMode.Dread)
                            run.RunModels.OfType<DreadRunModel>().Single().BeforeActEntered().GetAwaiter().GetResult();
                        manager.GenerateMap().GetAwaiter().GetResult();
                        var label = $"{mode} seed {seed} stop {index + 1}, custom={custom}, reload={reload}";
                        if (Journey.GetDisplay() is not { Met: null, Stops.Length: 3, Reachable.Count: 3 } display)
                            throw new InvalidOperationException($"{label}: expected three reachable stops");
                        var stops = display.Stops;
                        var stop = stops[index];
                        var type = run.Map!.GetPoint(stop)!.PointType;
                        covered.Add((mode, type));
                        var beforeMap = MapSnapshot(run.Map);
                        var path = Itinerary(run.Map, stops, stops[index..]);
                        foreach (var step in path.TakeWhile(c => c != stop))
                            run.AddVisitedMapCoord(step);
                        if (reload)
                        {
                            run.AddVisitedMapCoord(stop);
                            manager.SavedMapsToLoad = new() { [0] = RoundTrip(SerializableActMap.FromActMap(run.Map)) };
                            manager.GenerateMap().GetAwaiter().GetResult();
                            Check(run.Map is SavedActMap, "Expected saved map on load");
                        }

                        static string Serialize<T>(T value) =>
                            JsonSerializer.Serialize(value, JsonSerializationUtility.Options);
                        (string Rooms, string Odds, string Rng, string Shops) Snapshot() => (
                            Serialize(run.Act.GetRoomsDebug().ToSave()), Serialize(run.Odds.ToSerializable()),
                            Serialize(run.Rng.ToSerializable()), Serialize(run.Players[0].PlayerRng.Shops.ToSerializable()));
                        var before = Snapshot();
                        if (reload) manager.LoadIntoLatestMapCoord(null).GetAwaiter().GetResult();
                        else manager.EnterMapCoord(stop).GetAwaiter().GetResult();

                        var inventory = CheckArrival(run, stop, type, beforeMap, label, mode);
                        Check(before == Snapshot(), $"{label}: changed encounters, events, odds or RNG");
                        var items = string.Join(",", inventory.BlitzEntries.Select(e =>
                            $"{e.MerchantEntryType}/{e.GenerateHistoryEntry(false).modelId}/{e.Status}"));
                        shelf ??= items;
                        Check(shelf == items, $"{label}: load changed the initial shelf");

                        // Keep the native merchant on the room stack until the next
                        // transition. Simulate the intervening floors via the trail.
                        if (index + 1 < stops.Length)
                        {
                            var next = stops[index + 1];
                            var original = run.Map!.GetPoint(next)!.PointType;
                            foreach (var step in path.SkipWhile(c => c != stop).Skip(1).TakeWhile(c => c != next))
                                run.AddVisitedMapCoord(step);
                            manager.EnterMapCoord(next).GetAwaiter().GetResult();
                            Check(run.CurrentMapPointHistoryEntry?.MapPointType == original &&
                                run.CurrentRoom is not null &&
                                (run.CurrentRoom is not MerchantRoom || !manager.MerchantSynchronizer.GetLocalInventory().IsBlitzShop) &&
                                Journey.GetDisplay() is { Met: { } met, Stops.Length: 1 } && met == stop,
                                $"{label}: a later crossing reopened the travelling merchant");
                        }
                        if (mode == GameMode.Dread)
                            Check(run.AscensionLevel == 10 && run.IsCustomGame == custom &&
                                run.Dominion is { } dominion && dominion.Id == run.Act.DominionBossEncounter.GetDominion()?.Id,
                                $"{label}: lost Dread settings or the act's Dominion");
                    }
                    finally { manager.CleanUp(); }
                }
            }
            foreach (var mode in new[] { GameMode.Standard, GameMode.Dread })
                Check(covered.Contains((mode, MapPointType.Monster)) && covered.Contains((mode, MapPointType.Unknown)),
                    $"{mode}: both room types required");
            Console.WriteLine("Travel: Standard A0 and Dread A10 (normal and custom), native arrivals, loads, cancelled crossings, Shop history, unchanged RNG");

            const string fieldSeed = "J4A8KYW95N8L";
            var field = NewRun(fieldSeed, 10, []);
            LocalContext.NetId = net.NetId;
            manager.SetUpTest(field, net);
            try
            {
                manager.GenerateRooms();
                Replay(0, [2, 2, 3, 4, 3, 3, 3, 3, 2, 3, 4, 3]);
                Replay(1, [4, 5, 5, 6, 6, 5, 4, 3, 4]);
                Console.WriteLine($"Travel: {fieldSeed} A10, native Blitz shops at (3,12) and (4,9) with Spoils Map");
            }
            finally { manager.CleanUp(); }

            // Replay the reported trail without opening intermediate rooms or reading a player save.
            void Replay(int act, int[] columns)
            {
                field.CurrentActIndex = act;
                manager.GenerateMap().GetAwaiter().GetResult();
                var map = field.Map!;
                var player = field.Players.Single();
                var stop = new MapCoord(columns[^1], columns.Length);
                string label = $"{fieldSeed} A10 act {act + 1} {stop}";
                if (act == 1) CheckSpoilsMap(field, player.Deck.Cards.OfType<SpoilsMap>().Single());
                Check(Journey.GetDisplay() is { Stops: [var only], Met: null } && only == stop &&
                    map.GetPoint(stop)?.PointType == MapPointType.Monster, $"{label}: expected one marked monster");

                field.AddVisitedMapCoord(map.StartingMapPoint.coord);
                for (int row = 1; row <= columns.Length; row++)
                {
                    var point = map.GetPoint(columns[row - 1], row)!;
                    Check(field.CurrentMapPoint!.Children.Contains(point), $"{label}: invalid path at row {row}");
                    if (row == columns.Length) break;
                    field.AddVisitedMapCoord(point.coord);
                    // The Legends Were True on floor 7, then the treasure on act 2 row 8.
                    if (act == 0 && row == 6) player.Deck.AddInternal(field.CreateCard<SpoilsMap>(player));
                    if (act == 1 && row == 8)
                    {
                        var card = player.Deck.Cards.OfType<SpoilsMap>().Single();
                        Check(card.SpoilsCoord == point.coord, $"{label}: wrong treasure coordinate");
                        point.RemoveQuest(card);
                        player.Deck.RemoveInternal(card);
                    }
                }

                Check(Journey.GetDisplay() is { Met: null } display && display.Reachable.SetEquals([stop]),
                    $"{label}: marker not reachable on the preceding floor");
                var before = MapSnapshot(map);
                manager.EnterMapCoord(stop).GetAwaiter().GetResult();
                CheckArrival(field, stop, MapPointType.Monster, before, label);
                LeaveMerchant(field, manager.MerchantSynchronizer, (MerchantRoom)field.CurrentRoom!);
            }
        }
        finally { offline.UnpatchAll(offline.Id); }
    });

    private static MerchantInventory CheckArrival(RunState run, MapCoord stop, MapPointType type,
        string beforeMap, string label, GameMode expectedMode = GameMode.Standard)
    {
        Check(run.CurrentMapCoord == stop && run.CurrentMapPoint!.PointType == type &&
            MapSnapshot(run.Map!) == beforeMap && Journey.GetDisplay()?.Met == stop,
            $"{label}: changed the map or missed the destination");
        Check(run.CurrentRoomCount == 1 && run.CurrentRoom is MerchantRoom &&
            run.CurrentMapPointHistoryEntry is { MapPointType: MapPointType.Shop, Rooms: [{ RoomType: RoomType.Shop }] },
            $"{label}: unexpected room or history");
        var inventory = RunManager.Instance.MerchantSynchronizer.GetLocalInventory();
        Check(inventory is { IsBlitzShop: true, BlitzEntries.Count: 6, BlitzChoicesRemaining: 3 }
            && run.GameMode == expectedMode, $"{label}: wrong shelf or game mode");
        return inventory;
    }
}
