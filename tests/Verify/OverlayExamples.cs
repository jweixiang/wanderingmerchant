using Godot;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using WanderingMerchant;

internal static partial class Program
{
    private static void CheckOverlayExamples()
    {
        var manager = RunManager.Instance;
        static void CheckResize(RunState run, MapCoord[] stops, string label)
        {
            var rooms = run.Map!.GetAllMapPoints().ToArray();
            foreach (var size in new Vector2[] { new(1280, 720), new(1920, 1200), new(3440, 1440) })
                CheckOverlay(rooms, stops, $"{label}, {size}", run, size);
        }
        // Include the entrance where sliding the portrait horizontally cannot clear
        // both the player's path and the hovered room (61 at A10).
        foreach (var (seed, level, count) in new[]
        {
            ("MK76UL2YLY", 0, 3), ("UEAX0BQMXT", 0, 1), ("3177", 0, 1), ("1", 0, 2), ("61", 10, 3)
        })
        {
            var run = CreateRun(seed, level);
            manager.GenerateMap().GetAwaiter().GetResult();
            string label = $"Entrance {seed}, A{level}, act 1";
            var stops = CheckMap(run, Journey.PlanSeed(run), label).Stops;
            Check(stops.Length == count, $"{label}: changed stop count");
            CheckResize(run, stops, label);
        }

        // The third act here has a line of chests with no local route through
        // the apparent gap. Exercise both sides of that row at the native spacing.
        var wall = CreateRun("11", 10);
        for (int act = 0; act < 3; ++act)
        {
            wall.CurrentActIndex = act;
            manager.GenerateMap().GetAwaiter().GetResult();
            string label = $"Protected rooms 11, A10, act {act + 1}";
            var stops = CheckMap(wall, Journey.PlanSeed(wall), label).Stops;
            CheckResize(wall, stops, label);
        }

        // Geometry stress fixture, not a claim that the game offers this event
        // sequence. Use native point jitter and deliberately mark the lower chest.
        var narrow = CreateRun("1918", 10);
        narrow.CurrentActIndex = 2;
        narrow.Map = new GoldenPathActMap(narrow);
        narrow.Map.GetPoint(3, 8)!.AddQuest(narrow.CreateCard<SpoilsMap>(narrow.Players.Single()));
        var tight = Journey.GetDisplay()!.Stops;
        Check(tight is [{ row: 9 }], "Expected a single stop between two chests.");
        CheckOverlay(narrow.Map.GetAllMapPoints().ToArray(), tight, "Narrow Golden Path", narrow);
        CheckResize(narrow, tight, "Narrow Golden Path");

        // Include the three reported collisions and maps where a marker blocks the
        // route between two otherwise valid waypoints. Equip the coat on the live map.
        foreach (var (seed, level, spoils) in new[]
        {
            ("100061", 10, true), ("100005", 0, true), ("100816", 1, true), ("100880", 10, false),
            ("100060", 1, true), ("100123", 1, false), ("100443", 0, false), ("100616", 10, false),
            ("100096", 1, true)
        })
        {
            string label = $"Fur Coat {seed}, A{level}, act 2, Spoils Map={spoils}";
            var run = CreateRun(seed, level);
            manager.GenerateMap().GetAwaiter().GetResult();
            _ = Journey.GetDisplay();
            var player = run.Players.Single();
            var card = spoils ? run.CreateCard<SpoilsMap>(player) : null;
            if (card != null) player.Deck.AddInternal(card);
            run.CurrentActIndex = 1;
            manager.GenerateMap().GetAwaiter().GetResult();
            var map = run.Map!;
            var stops = Journey.GetDisplay()?.Stops ?? [];
            run.AddVisitedMapCoord(map.StartingMapPoint.coord);
            var coat = (FurCoat)ModelDb.Relic<FurCoat>().ToMutable();
            player.AddRelicInternal(coat, -1, true);
            coat.AfterObtained().GetAwaiter().GetResult();
            var rooms = map.GetAllMapPoints().ToArray();
            Check(ReferenceEquals(run.Map, map) && stops.Length > 0 && Journey.GetDisplay()!.Stops.SequenceEqual(stops),
                $"{label}: coat changed the map or stops");
            Check(rooms.Any(p => p.Quests.Any(q => ReferenceEquals(q, coat))), $"{label}: missing coat markers");
            if (card != null) CheckSpoilsMap(run, card);
            if (seed == "100005")
            {
                Check(map.GetPoint(1, 3)!.Quests.Any(q => ReferenceEquals(q, coat)), $"{label}: missing row 3 marker");
                for (int row = 1; row <= 3; row++)
                {
                    var next = map.GetPoint(0, row)!;
                    Check(MapTravel.GetTravelablePointsFrom(run, run.CurrentMapPoint!).Contains(next),
                        $"{label}: invalid walk to {next.coord}");
                    run.AddVisitedMapCoord(next.coord);
                }
            }
            CheckOverlay(rooms, stops, label, run);
            CheckResize(run, stops, label);
        }
        Console.WriteLine("Overlay: 5 entrances, 3 acts, narrow Golden Path, 9 Fur Coat layouts, 4 viewport sizes, icon clearance and portrait hover");
    }
}
