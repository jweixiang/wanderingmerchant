using System.Runtime.Loader;
using System.Security.Cryptography;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using WanderingMerchant;

internal static class ReleaseReplay
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2) throw new ArgumentException("Expected extracted DLL path and SHA256.");
            string path = Path.GetFullPath(args[0]);
            AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            Program.ReplayFirstMeetings(path, args[1]);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Release replay failed: {e}");
            return 1;
        }
    }
}

internal static partial class Program
{
    internal static void ReplayFirstMeetings(string path, string expectedHash)
    {
        string loaded = typeof(ModEntry).Assembly.Location;
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(loaded)));
        Check(loaded == path && hash == expectedHash, $"Unexpected module: {loaded} SHA256 {hash}");
        Console.WriteLine($"Loaded {loaded} SHA256 {hash}");
        Initialize();

        int[] regular = new int[4], boosted = new int[4];
        int wrong = 0, missed = 0, monsters = 0, unknowns = 0;
        for (int seed = 1; seed <= 120; seed++)
        {
            var run = CreateRun(seed.ToString(), 0);
            RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
            if (Journey.GetDisplay() is not { Stops.Length: > 0 and <= 3 } display)
                throw new InvalidOperationException($"Missing or invalid stop count for seed {seed}.");
            var stops = display.Stops;
            int count = stops.Length;
            var map = run.Map!;
            var start = map.StartingMapPoint;
            var nodes = map.GetAllMapPoints().Append(start).DistinctBy(p => p.coord)
                .OrderBy(p => p.coord.row).ThenBy(p => p.coord.col).ToArray();
            // Keep one ordinary path per position that has not already met the merchant.
            var paths = new Dictionary<MapCoord, MapCoord[]> { [start.coord] = [start.coord] };
            foreach (var node in nodes)
            {
                if (!paths.TryGetValue(node.coord, out var pathToNode) || stops.Contains(node.coord)) continue;
                foreach (var child in node.Children) paths.TryAdd(child.coord, [.. pathToNode, child.coord]);
            }

            Check(paths.ContainsKey(map.BossMapPoint.coord), $"Seed {seed}: no complete bypass.");
            foreach (var stop in stops)
            {
                // These prefixes never pass through another stop, even for a third meeting point.
                Check(paths.ContainsKey(stop), $"Seed {seed}: no independent walk to {stop}.");
                run.ClearVisitedMapCoordsDebug();
                foreach (var coord in paths[stop]) run.AddVisitedMapCoord(coord);
                Check(Journey.GetDisplay() is { Reachable.Count: 0 } met && met.Met == stop &&
                    met.Stops.SequenceEqual([stop]), $"Seed {seed}: visiting {stop} did not retire the other stops.");
                var type = map.GetPoint(stop)!.PointType;
                Check(Journey.ResolveEntry(type, null) == MapPointType.Shop,
                    $"Seed {seed}: the first {type} stop at {stop} was not replaced.");
                switch (type)
                {
                    case MapPointType.Monster: monsters++; break;
                    case MapPointType.Unknown: unknowns++; break;
                    default: throw new InvalidOperationException($"Seed {seed}: special room selected at {stop}.");
                }
            }

            foreach (bool flying in new[] { false, true })
            {
                if (flying)
                {
                    var boots = (WingedBoots)ModelDb.Relic<WingedBoots>().ToMutable();
                    run.Players[0].AddRelicInternal(boots, -1, true);
                    boots.TimesUsed = boots.DisplayAmount - 1;
                    Check(boots.DisplayAmount == 1, "Expected one remaining flight.");
                }
                foreach (var node in nodes)
                {
                    if (node.coord.row >= stops[^1].row || stops.Contains(node.coord) ||
                        !paths.TryGetValue(node.coord, out var trail)) continue;
                    run.ClearVisitedMapCoordsDebug();
                    foreach (var coord in trail) run.AddVisitedMapCoord(coord);
                    var walking = WalkingFirstStops(node, stops);
                    var shown = Journey.GetDisplay()?.Reachable;
                    if (!flying)
                    {
                        regular[count]++;
                        Check(Journey.ResolveEntry(node.PointType, null) == node.PointType,
                            $"Seed {seed}: unmarked room at {node.coord} was replaced.");
                        if (shown?.SetEquals(walking) != true)
                        {
                            wrong++;
                            if (wrong == 1)
                                Console.Error.WriteLine($"First walking mismatch: seed {seed}, row {node.coord.row}, column {node.coord.col}.");
                        }
                        continue;
                    }

                    var direct = MapTravel.GetTravelablePointsFrom(run, node).Select(p => p.coord)
                        .Where(c => stops.Contains(c) && !walking.Contains(c)).ToArray();
                    if (direct.Length == 0) continue;
                    boosted[count]++;
                    if (shown == null || !direct.All(shown.Contains))
                    {
                        missed++;
                        if (missed == 1)
                            Console.Error.WriteLine($"First missing direct flight: seed {seed}, row {node.coord.row}, column {node.coord.col}.");
                    }
                }
            }
        }
        Console.WriteLine($"Walking: {regular.Sum()} positions ({string.Join(", ", regular.Skip(1))}), {wrong} incorrect. " +
            $"One flight: {boosted.Sum()} positions ({string.Join(", ", boosted.Skip(1))}), {missed} missed.");
        Console.WriteLine($"First meetings: {monsters} monsters, {unknowns} unknowns.");
        Check(regular.SequenceEqual([0, 1371, 1130, 1419]) && boosted.SequenceEqual([0, 164, 167, 317]) &&
            monsters == 149 && unknowns == 77, "Release replay coverage changed.");
        Check(wrong == 0 && missed == 0, "Incorrect first meeting display in the packaged DLL.");

        // The full verifier installs another travel hook first. Exercise the
        // packaged DLL on its own as well, through the actual room transition.
        CheckNativeMerchantTravel();
    }

    // Independent oracle: follow map edges and end each branch as soon as it hits a stop.
    private static HashSet<MapCoord> WalkingFirstStops(MapPoint origin, MapCoord[] stops)
    {
        var seen = new HashSet<MapCoord>();
        var first = new HashSet<MapCoord>();
        void Visit(MapPoint node)
        {
            if (!seen.Add(node.coord)) return;
            if (stops.Contains(node.coord)) first.Add(node.coord);
            else foreach (var child in node.Children) Visit(child);
        }
        Visit(origin);
        return first;
    }
}
