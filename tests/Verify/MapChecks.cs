using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Runs;
using WanderingMerchant;

internal static partial class Program
{
    private sealed record Stop(int Row, int Column,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PointType = null);
    private sealed record ActResult(string Seed, int Act, Stop[]? Stops, bool? SeparateBranches, string? Error,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TargetCount = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Stop? Treasure = null);

    private static void CheckMaps(int seeds, string? singleSeed, string? reportPath, int ascension, int start, string? gpuMode, bool spoilsMap)
    {
        string? canonical = singleSeed == null ? null : CanonicalSeed(singleSeed);
        string Reproduce(string? raw)
        {
            // PowerShell also treats typographic single quotes as string delimiters.
            static string Quote(string value) => $"'{Regex.Replace(value, @"['\u2018-\u201B]", "$&$&")}'";
            // The wrapper rejects option-like arguments. Reproduce a literal seed with
            // the same explicit syntax that admitted it in the direct CLI.
            if (raw?.StartsWith("--", StringComparison.Ordinal) == true)
                return $"dotnet run --project tests/Verify -c GpuVerify -p:Optimize=true -- {Quote("--seed=" + raw)}" +
                    $" --ascension {ascension}" + (gpuMode == null ? "" : $" {gpuMode}") + (spoilsMap ? " --spoils-map" : "");
            string selection = raw == null ? $"-Seeds {seeds}" + (start == 1 ? "" : $" -StartSeed {start}") :
                $"-Seed {Quote(raw)}";
            string mode = gpuMode switch { "--gpu" => " -Gpu", "--check-gpu" => " -CheckGpu", _ => "" };
            return $"./scripts/verify-maps.ps1 {selection} -Ascension {ascension}{mode}{(spoilsMap ? " -SpoilsMap" : "")}";
        }

        Console.WriteLine($"Simulation: single-player standard, Ironclad, all unlocks, ascension {ascension}, no modifiers.");
        if (spoilsMap) Console.WriteLine("Scenario: gain Spoils Map in act 1, check act 2 only.");
        if (singleSeed != null)
            Console.WriteLine($"Raw seed: {JsonSerializer.Serialize(singleSeed)}, canonical seed: {canonical}");
        else
            Console.WriteLine($"Seed range: {start}..{(long)start + seeds - 1}");
        if (reportPath != null)
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        // Keep at most one seed's results in memory, even for multi-million-act reports.
        using var file = reportPath == null ? null : File.Create(reportPath);
        using var report = file == null ? null : new Utf8JsonWriter(file, new() { Indented = true });
        report?.WriteStartObject();
        report?.WriteStartArray("Results");
        List<ActResult>? results = report == null ? null : new(3);
        long[] counts = new long[4], separated = new long[4];
        long downgraded = 0, monsters = 0, unknowns = 0;
        int failures = 0;
        for (long i = 1; i <= seeds; i++)
        {
            string seed = canonical ?? (start + i - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            int act = 0;
            try
            {
                var run = CreateRun(seed, ascension);
                Check(run.Rng.StringSeed == seed && run.AscensionLevel == ascension, "Run seed or ascension mismatch.");
                SpoilsMap? card = null;
                if (spoilsMap)
                {
                    // Prime the merchant's act-1 cache before gaining the quest card.
                    act = 1;
                    Check(run.CurrentActIndex == 0, "Expected to start in act 1.");
                    RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
                    Check(run.Map is StandardActMap, "Expected a standard map before gaining Spoils Map.");
                    _ = Journey.GetDisplay();
                    var player = run.Players[0];
                    card = run.CreateCard<SpoilsMap>(player);
                    player.Deck.AddInternal(card);
                    Check(card.Pile == player.Deck && card.SpoilsActIndex == 1, "Spoils Map not equipped for act 2.");
                }
                for (act = spoilsMap ? 2 : 1; act <= (spoilsMap ? 2 : 3); act++)
                {
                    run.CurrentActIndex = act - 1;
                    RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
                    if (card == null) Check(run.Map is StandardActMap, "Expected standard map.");
                    else CheckSpoilsMap(run, card);
                    string key = Journey.PlanSeed(run);
                    int target = RoutePlanner.TargetCount(key);
                    var (stops, split) = CheckMap(run, key, $"Seed {seed}, act {act}");
                    if (card != null) CheckSpoilsMap(run, card);
                    counts[stops.Length]++;
                    if (split) separated[stops.Length]++;
                    if (stops.Length < target) downgraded++;
                    foreach (var stop in stops)
                        if (run.Map!.GetPoint(stop)!.PointType == MapPointType.Monster) monsters++;
                        else unknowns++;
                    string TypeAt(MapCoord c) => run.Map!.GetPoint(c)!.PointType.ToString();
                    results?.Add(new(seed, act, stops.Select(c => new Stop(c.row, c.col, TypeAt(c))).ToArray(), split, null, target,
                        card?.SpoilsCoord is { } t ? new Stop(t.row, t.col) : null));
                    if (singleSeed != null)
                    {
                        if (card?.SpoilsCoord is { } treasure)
                            Console.WriteLine($"SpoilsActMap: treasure at row {treasure.row}, col {treasure.col}.");
                        string positions = stops.Length == 0 ? "none" :
                            string.Join(", ", stops.Select(c => $"(row {c.row}, col {c.col}) {TypeAt(c)}"));
                        Console.WriteLine($"Seed {seed}, act {act}, target {target}: {positions}{(split ? " [separate branches]" : "")}");
                    }
                }
            }
            catch (Exception e)
            {
                // A failed generation may leave run state unusable. Resume with a fresh seed.
                failures++;
                results?.Add(new(seed, act, null, null, e.Message));
                Console.Error.WriteLine($"FAIL: seed {seed}, {(act == 0 ? "run setup" : $"act {act}")}: {e}");
                Console.Error.WriteLine($"Reproduce: {Reproduce(singleSeed ?? seed)}");
            }
            if (results != null)
            {
                foreach (var result in results) JsonSerializer.Serialize(report!, result);
                results.Clear();
            }
            if (i % 100 == 0 && i < seeds)
                Console.WriteLine($"Checked {i}/{seeds} seeds, {failures} failed.");
        }
        Console.WriteLine($"Maps: {seeds} seeds, {counts.Sum()} acts, {counts[3]} triples ({separated[3]} on separate branches), " +
            $"{counts[2]} pairs ({separated[2]} on separate branches), {counts[1]} singles, {counts[0]} empty, {downgraded} below target");
        Console.WriteLine($"Stops: {monsters} monsters, {unknowns} unknowns");
        if (spoilsMap) Console.WriteLine($"SpoilsActMap: {counts.Sum()} act 2 maps with marked treasure.");
        if (report != null)
        {
            report.WriteEndArray();
            report.WriteNumber("Seeds", seeds);
            report.WriteNumber("FailedSeeds", failures);
            report.WriteNumber("PassedActs", counts.Sum());
            report.WriteNumber("Triples", counts[3]);
            report.WriteNumber("SeparateTriples", separated[3]);
            report.WriteNumber("Pairs", counts[2]);
            report.WriteNumber("SeparatePairs", separated[2]);
            report.WriteNumber("Singles", counts[1]);
            report.WriteNumber("Empty", counts[0]);
            report.WriteNumber("BelowTarget", downgraded);
            report.WriteNumber("MonsterStops", monsters);
            report.WriteNumber("UnknownStops", unknowns);
            if (spoilsMap) report.WriteString("Scenario", "SpoilsMapAct2");
            report.WriteString("RawSeed", singleSeed);
            report.WriteString("CanonicalSeed", canonical);
            report.WriteString("Reproduce", Reproduce(singleSeed));
            report.WritePropertyName("Simulation");
            JsonSerializer.Serialize(report, new
            {
                Character = "Ironclad", Players = 1, GameMode = "Standard", IsCustom = false,
                Unlocks = "All", AllActsSeen = true, Ascension = ascension, Modifiers = Array.Empty<string>(),
                GameModuleId = typeof(RunState).Module.ModuleVersionId
            });
            report.WriteEndObject();
            report.Flush();
            Console.WriteLine($"Report: {reportPath}");
        }
        Check(failures == 0, $"{failures}/{seeds} seeds failed. Reproduce: {Reproduce(singleSeed)}");
    }

    private static void CheckSpoilsMap(RunState run, SpoilsMap card)
    {
        Check(run.CurrentActIndex == 1 && run.Map is SpoilsActMap, "Expected a generated act 2 Spoils Map.");
        var map = run.Map!;
        var player = run.Players.Single();
        var chest = map.GetPoint(map.GetColumnCount() / 2, map.GetRowCount() - 7);
        Check(chest is { PointType: MapPointType.Treasure } &&
            ReferenceEquals(map.GetPointsInRow(chest.coord.row).Single(), chest), "Unexpected Spoils Map chest.");

        // Hoarder creates three distinct cards for one chest. Match by current deck identity.
        var missing = new HashSet<SpoilsMap>(ReferenceEqualityComparer.Instance);
        foreach (var copy in player.Deck.Cards.OfType<SpoilsMap>())
            Check(ReferenceEquals(copy.Owner, player) && ReferenceEquals(copy.Pile, player.Deck) &&
                copy.SpoilsActIndex == run.CurrentActIndex && copy.SpoilsCoord == chest!.coord && missing.Add(copy),
                "Invalid Spoils Map card, owner, act or treasure coordinate.");
        Check(missing.Contains(card), "Expected Spoils Map card is absent from the current deck.");

        foreach (var point in PointsIncludingEndpoints(map))
        {
            Check(point.PointType != MapPointType.Treasure || ReferenceEquals(point, chest),
                "Unexpected second Spoils Map treasure.");
            foreach (var quest in point.Quests)
            {
                if (quest is not SpoilsMap marker) continue;
                Check(ReferenceEquals(point, chest), "Spoils Map marker on the wrong room.");
                Check(missing.Remove(marker), "Duplicate or foreign Spoils Map marker.");
            }
        }
        Check(missing.Count == 0, "Missing Spoils Map marker for a deck card.");
    }

    private static IEnumerable<MapPoint> PointsIncludingEndpoints(ActMap map)
    {
        var points = map.GetAllMapPoints().Append(map.StartingMapPoint).Append(map.BossMapPoint);
        return map.SecondBossMapPoint is { } second ? points.Append(second) : points;
    }

    private static string MapSnapshot(ActMap map)
    {
        return string.Join(";", PointsIncludingEndpoints(map).OrderBy(p => p.coord.row).ThenBy(p => p.coord.col)
            .Select(p => $"{p.coord}/{p.PointType}/{string.Join(",", p.Children
                .OrderBy(c => c.coord.row).ThenBy(c => c.coord.col).Select(c => c.coord))}"));
    }

    private static (MapCoord[] Stops, bool Split) CheckMap(RunState run, string seed, string label)
    {
        var map = run.Map!;
        bool doubleBoss = run.AscensionLevel == 10 && run.CurrentActIndex == run.Acts.Count - 1;
        Check((map.SecondBossMapPoint != null) == doubleBoss &&
            (map.SecondBossMapPoint is not { } second || map.BossMapPoint.Children.Contains(second)),
            $"{label}: incorrect final boss layout");
        int n = map.BossMapPoint.coord.row - 1;
        var points = map.GetAllMapPoints().Where(p => p.coord.row > 0 && p.coord.row <= n).ToArray();
        var reserved = points.Where(p => p.PointType == MapPointType.Treasure ||
            (p.PointType == MapPointType.RestSite && p.Children.Contains(map.BossMapPoint)))
            .Select(p => p.coord.row).ToHashSet();
        var rooms = points.Where(p => (p.PointType is MapPointType.Monster or MapPointType.Unknown)
                && !reserved.Contains(p.coord.row))
            .Select(p => p.coord).ToArray();
        var early = rooms.Where(c => 25 * n <= 100 * c.row && 100 * c.row <= 40 * n).ToArray();
        var middle = rooms.Where(c => 40 * n < 100 * c.row && 100 * c.row < 65 * n).ToArray();
        var late = rooms.Where(c => 65 * n <= 100 * c.row && 100 * c.row <= 80 * n).ToArray();

        // Walk from the start and collect the exact subsets visited by complete paths.
        HashSet<int> Patterns(MapCoord[] route)
        {
            HashSet<(MapCoord, int)> seen = [];
            HashSet<int> patterns = [];
            void Visit(MapPoint p, int mask)
            {
                int index = Array.IndexOf(route, p.coord);
                if (index >= 0) mask |= 1 << index;
                if (!seen.Add((p.coord, mask))) return;
                if (p.coord == map.BossMapPoint.coord) patterns.Add(mask);
                else foreach (var child in p.Children) Visit(child, mask);
            }
            Visit(map.StartingMapPoint, 0);
            return patterns;
        }

        IEnumerable<MapCoord[]> Routes(int count)
        {
            if (count == 1)
            {
                foreach (var c in rooms.Where(c => 25 * n <= 100 * c.row && 100 * c.row <= 80 * n))
                    yield return [c];
                yield break;
            }

            foreach (var a in early)
            foreach (var c in late)
            {
                if (count == 2 && c.row - a.row >= 4) yield return [a, c];
                if (count != 3) continue;
                foreach (var b in middle)
                    if (b.row - a.row >= 3 && c.row - b.row >= 3) yield return [a, b, c];
            }
        }
        bool Independent(MapCoord[] route)
        {
            var patterns = Patterns(route);
            return patterns.Contains(0) && Enumerable.Range(0, route.Length).All(i => patterns.Contains(1 << i));
        }
        bool NearShop(MapCoord c) => points.Any(p => p.Children.Any(child =>
            (p.coord == c && child.PointType == MapPointType.Shop) || (child.coord == c && p.PointType == MapPointType.Shop)));

        var before = MapSnapshot(map);
        var plan = RoutePlanner.Create(map, seed);
        var again = RoutePlanner.Create(map, seed);
        var stops = plan.Stops;
        Check(stops.SequenceEqual(again.Stops), $"{label}: unstable stops");
        var display = Journey.GetDisplay();
        Check(!Journey.IsMerchantStop(MapPointType.Monster) && !Journey.IsMerchantStop(MapPointType.Unknown),
            $"{label}: shop available before meeting");
        Check(stops.Length == 0 ? display == null :
            display is { Current: null, Met: null } && display.Stops.SequenceEqual(stops) &&
            display.Reachable.SetEquals(stops), $"{label}: initial display out of sync");
        Check(before == MapSnapshot(map), $"{label}: planning modified player paths");
        int target = RoutePlanner.TargetCount(seed);
        Check(target is >= 1 and <= 3 && stops.Length <= target, $"{label}: invalid target or too many stops");
        for (int count = target; count > stops.Length; --count)
            Check(!Routes(count).Any(Independent), $"{label}: missed valid {count}-stop route");

        if (stops.Length > 0)
        {
            Check(Routes(stops.Length).Any(route => route.SequenceEqual(stops)) && Independent(stops),
                $"{label}: invalid rooms, spacing, or no independent route");
            if (stops.Any(NearShop))
                Check(!Routes(stops.Length).Any(route => !route.Any(NearShop) && Independent(route)),
                    $"{label}: missed a route away from shops");
            CheckOverlay(points, stops, label, run);
        }
        // A split means no original path visits all stops. Check every branch below.
        bool split = stops.Length > 1 && !Patterns(stops).Contains((1 << stops.Length) - 1);

        static bool CanReach(MapPoint p, MapCoord target) => p.coord == target
            || (p.coord.row < target.row && p.Children.Any(c => CanReach(c, target)));
        Check(RoutePlanner.Reachable(map, null, stops).SetEquals(stops), $"{label}: initial reachability");
        foreach (var point in points)
            Check(RoutePlanner.Reachable(map, point.coord, stops).SetEquals(stops.Where(c => CanReach(point, c))),
                $"{label}: wrong reachable stops from {point.coord}");
        CheckFirstMeetingDisplays(run, map, stops, label);
        Check(before == MapSnapshot(map), $"{label}: map modified");
        return (stops, split);
    }

    private static void CheckFirstMeetingDisplays(RunState run, ActMap map, MapCoord[] stops, string label)
    {
        // For every still-unmet prefix, combine the first stops of its suffixes bottom-up.
        // At a merge, any one such prefix suffices: the remaining paths are identical.
        Dictionary<MapCoord, HashSet<MapCoord>> first = [];
        List<MapCoord> trail = [];
        HashSet<MapCoord> Visit(MapPoint point)
        {
            var coord = point.coord;
            if (first.TryGetValue(coord, out var cached)) return cached;
            if (stops.Contains(coord)) return first[coord] = [coord];

            trail.Add(coord);
            HashSet<MapCoord> expected = [];
            foreach (var child in point.Children)
                expected.UnionWith(Visit(child));

            run.ClearVisitedMapCoordsDebug();
            foreach (var step in trail) run.AddVisitedMapCoord(step);
            var display = Journey.GetDisplay();
            if (stops.Length == 0 || coord.row > stops[^1].row)
                Check(display == null, $"{label}: unexpected merchant after all stops at {coord}");
            else if (display is not { Met: null } || display.Current != coord || !display.Reachable.SetEquals(expected))
                throw new InvalidOperationException($"{label}: first meetings at {coord}, expected [{string.Join(", ", expected)}], " +
                    $"got {(display == null ? "no display" : $"[{string.Join(", ", display.Reachable)}]")}");

            trail.RemoveAt(trail.Count - 1);
            return first[coord] = expected;
        }

        Check(run.VisitedMapCoords.Count == 0, $"{label}: expected an empty trail at act start");
        try { Visit(map.StartingMapPoint); }
        finally { run.ClearVisitedMapCoordsDebug(); }
    }
}

