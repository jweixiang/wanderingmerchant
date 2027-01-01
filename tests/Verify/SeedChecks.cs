using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Runs;
using WanderingMerchant;

internal static partial class Program
{
    private static void CheckSeedInputs()
    {
        const string canonical = "0123";
        var baseline = new List<(string Map, MapCoord[] Stops)>();
        foreach (var (raw, level) in new[] { (canonical, 0), ("oi23", 0), (" OI23 ", 0), (canonical, 1), (canonical, 10) })
        {
            string seed = CanonicalSeed(raw);
            Check(seed == canonical, $"Seed '{raw}' normalized to '{seed}' instead of '{canonical}'.");
            var run = CreateRun(seed, level);
            var manager = RunManager.Instance;
            string label = $"Seed '{raw}', ascension {level}";
            Check(run.Rng.StringSeed == canonical && run.AscensionLevel == level &&
                run is { GameMode: GameMode.Standard, IsCustomGame: false, Players.Count: 1, Modifiers.Count: 0 } &&
                run.Players[0].Character is Ironclad, $"{label}: incorrect run setup");
            Check(manager.HasAscension(AscensionLevel.DoubleBoss) == (level == 10) &&
                new MapPointTypeCounts(0, 0).NumOfElites == (level == 0 ? 5 : 8), $"{label}: incorrect ascension effects");

            for (int index = 0; index < 3; index++)
            {
                run.CurrentActIndex = index;
                manager.GenerateMap().GetAwaiter().GetResult();
                string act = $"{label}, act {index + 1}";
                Check(run.Map is StandardActMap, $"{act}: expected standard map");
                if (index == 0)
                    Check(run.Map!.StartingMapPoint.PointType == MapPointType.Ancient, $"{act}: missing ancient");
                string planSeed = Journey.PlanSeed(run);
                if (raw == canonical)
                {
                    var stops = CheckMap(run, planSeed, act).Stops;
                    if (level == 0) baseline.Add((MapSnapshot(run.Map!), stops));
                    continue;
                }

                var expected = baseline[index];
                Check(MapSnapshot(run.Map!) == expected.Map, $"{act}: different nodes or edges");
                Check(RoutePlanner.Create(run.Map!, planSeed).Stops.SequenceEqual(expected.Stops), $"{act}: different stops");
            }
        }
        CheckActSeed();
    }

    // Match Stitch's optional API without requiring another mod in the test install.
    private static class StitchFixture
    {
        public static bool TryGetActSeedText(RunState run, int act, out string seed)
        {
            seed = act == 1 ? "19" : " ";
            return ReferenceEquals(run, RunManager.Instance.DebugOnlyGetState());
        }
    }

    private static void CheckActSeed()
    {
        static string Resolve(RunState run) => ActSeed.Resolve(run, () => typeof(StitchFixture));
        var target = CreateRun("19");
        target.CurrentActIndex = 1;
        RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
        var map = target.Map!;
        var expected = RoutePlanner.Create(map, Journey.PlanSeed(target)).Stops;
        Check(expected.Select(p => (p.row, p.col)).SequenceEqual([(6, 6)]) &&
            map.GetPoint(expected[0])!.PointType == MapPointType.Monster,
            "Unexpected seed 19 control map.");

        var run = CreateRun("1", 0, ModelDb.Modifier<Flight>().ToMutable());
        Check(Resolve(run) == "1", "Act 1 must use the opening seed.");
        run.CurrentActIndex = 1;
        run.Map = map; // Map-only fallback keeps the run and player streams on 1.
        Check(Journey.PlanSeed(run) == "1/act/2" && ActSeed.Resolve(run, () => typeof(object)) == "1",
            "Missing or incompatible Stitch changed a custom run.");
        string key = $"{Resolve(run)}/act/2";
        Check(key == "19/act/2" && RoutePlanner.Create(map, key).Stops.SequenceEqual(expected)
            && !RoutePlanner.Create(map, "1/act/2").Stops.SequenceEqual(expected),
            "Map-only Stitch did not select seed 19's act 2 stops.");
        run.CurrentActIndex = 2;
        Check(Resolve(run) == "1", "Blank act 3 reused an earlier act seed.");
        run.CurrentActIndex = 1;
        var legacy = CreateRun("old1", 0, ModelDb.Modifier<Flight>().ToMutable());
        legacy.CurrentActIndex = 1;
        Check(Resolve(run) == "1" && Journey.PlanSeed(legacy) == "old1/act/2",
            "Unowned or legacy run did not keep its opening seed.");
    }
}
