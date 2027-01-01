using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using WanderingMerchant;

internal static partial class Program
{
    private static void CheckGoldenCompass() => WithOfflineTestMode(() =>
    {
        var manager = RunManager.Instance;
        // These Tezcatara seeds cover all three eligible rooms. With Spoils Map,
        // seed 22 also keeps the old stop's coordinate on the replacement map.
        foreach (var (seed, spoils, row) in new[] { ("14", false, 5), ("49", false, 7), ("22", false, 9), ("22", true, 9) })
        {
            string label = $"Golden Compass {seed}, Spoils Map={spoils}";
            var run = CreateRun(seed);
            var player = run.Players.Single();
            if (spoils) player.Deck.AddInternal(run.CreateCard<SpoilsMap>(player));
            run.CurrentActIndex = 1;
            manager.GenerateMap().GetAwaiter().GetResult();
            var previous = run.Map!;
            run.AddVisitedMapCoord(previous.StartingMapPoint.coord);
            var original = Journey.GetDisplay()?.Stops ?? [];
            Check(run.Act.Ancient is Tezcatara && original.Length > 0 &&
                (spoils ? previous is SpoilsActMap : previous is StandardActMap), $"{label}: wrong initial map");
            if (spoils) Check(original.SequenceEqual([new MapCoord(3, 7)]), $"{label}: expected a live old stop");

            // Use the ancient option's obtain command. The relic itself regenerates the map.
            RelicCmd.Obtain<GoldenCompass>(player).GetAwaiter().GetResult();
            var stop = new MapCoord(3, row);
            Check(run.Map is GoldenPathActMap && !original.Contains(stop), $"{label}: map was not replaced");
            CheckPlan();
            CheckOverlay(run.Map!.GetAllMapPoints().ToArray(), [stop], label, run);
            Reload();
            CheckPlan();

            while (run.CurrentMapPoint != run.Map!.BossMapPoint)
            {
                var next = run.CurrentMapPoint!.Children.Single();
                run.AddVisitedMapCoord(next.coord);
                if (next.coord == stop) Reload();
                var expected = next.coord == stop ? MapPointType.Shop : next.PointType;
                Check(Journey.ResolveEntry(next.PointType, null) == expected, $"{label}: wrong room at {next.coord}");
                if (next.coord.row >= row)
                    Check(Journey.GetDisplay()?.Met == stop, $"{label}: lost first meeting at {next.coord}");
            }

            run.CurrentActIndex = 2;
            manager.GenerateMap().GetAwaiter().GetResult();
            Check(run.Map is StandardActMap && run.VisitedMapCoords.Count == 0 &&
                Journey.GetDisplay() is { Met: null, Stops.Length: > 0 }, $"{label}: stale route in act 3");
            _ = Itinerary(run.Map!, Journey.GetDisplay()!.Stops); // Ordinary maps must allow a bypass again.

            void CheckPlan()
            {
                Check(player.GetRelic<GoldenCompass>()?.GoldenPathAct == 1 &&
                    run.CurrentMapPoint == run.Map!.StartingMapPoint &&
                    run.Map.GetPoint(stop)?.PointType is MapPointType.Monster or MapPointType.Unknown &&
                    Journey.GetDisplay() is { Met: null, Stops: [var target] } display && target == stop &&
                    display.Reachable.SetEquals([stop]), $"{label}: wrong route on {run.Map!.GetType().Name}");
                if (!spoils) return;
                var card = player.Deck.Cards.OfType<SpoilsMap>().Single();
                var chest = run.Map!.GetPoint(3, 8)!;
                Check(chest.PointType == MapPointType.Treasure && card.SpoilsCoord == chest.coord &&
                    chest.Quests.Contains(card), $"{label}: missing treasure quest after reroll");
            }

            void Reload()
            {
                var map = RoundTrip(SerializableActMap.FromActMap(run.Map!));
                var trail = RoundTrip(run.VisitedMapCoords.ToList());
                var compass = RoundTrip(player.GetRelic<GoldenCompass>()!.ToSerializable());
                var card = spoils ? RoundTrip(player.Deck.Cards.OfType<SpoilsMap>().Single().ToSerializable()) : null;
                run = CreateRun(seed);
                player = run.Players.Single();
                run.CurrentActIndex = 1;
                player.AddRelicInternal(RelicModel.FromSerializable(compass), silent: true);
                if (card != null) player.Deck.AddInternal(run.LoadCard(card, player));
                foreach (var coord in trail) run.AddVisitedMapCoord(coord);
                manager.SavedMapsToLoad = new() { [1] = map };
                manager.GenerateMap().GetAwaiter().GetResult();
                Check(run.Map is SavedActMap && run.VisitedMapCoords.SequenceEqual(trail), $"{label}: reload failed");
            }
        }
        Console.WriteLine("Golden Compass: replaced normal and Spoils maps, one stop, treasure quest, save/reload and act 3");
    });
}
