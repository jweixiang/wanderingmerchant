using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Random;

namespace WanderingMerchant;

// Only intersections with the player's map. Never add merchant edges to the ActMap.
internal sealed record RoutePlan(MapCoord[] Stops);

internal static class RoutePlanner
{
    internal static int TargetCount(string seed) =>
        1 + new Rng(StringHelper.GetDeterministicHashCode(seed), "wandering_merchant.stop_count").NextInt(3);

    internal static bool ProtectedRoom(MapPoint point) =>
        point.PointType == MapPointType.Treasure || (point.PointType == MapPointType.RestSite &&
            point.Children.Any(child => child.PointType == MapPointType.Boss));

    internal static RoutePlan Create(ActMap map, string seed, bool restoredGoldenPath = false)
    {
        var start = map.StartingMapPoint;
        var boss = map.BossMapPoint;
        int rows = boss.coord.row - start.coord.row - 1;
        if (rows <= 0)
            return new([]);

        var nodes = map.GetAllMapPoints()
            .Where(p => p.coord.row > start.coord.row && p.coord.row < boss.coord.row)
            .OrderBy(p => p.coord.row).ThenBy(p => p.coord.col).Prepend(start).ToArray();
        var protectedRows = nodes.Where(ProtectedRoom).Select(p => p.coord.row).ToHashSet();
        var nearShop = new HashSet<MapCoord>();
        foreach (var p in nodes)
        foreach (var child in p.Children)
        {
            if (p.PointType == MapPointType.Shop) nearShop.Add(child.coord);
            if (child.PointType == MapPointType.Shop) nearShop.Add(p.coord);
        }

        MapCoord[] Candidates(int low, int high) => nodes.Where(p =>
        {
            int position = 100 * (p.coord.row - start.coord.row);
            // Never roll an unknown room to plan a stop.
            return (p.PointType is MapPointType.Monster or MapPointType.Unknown)
                && !protectedRows.Contains(p.coord.row)
                && position >= low && position <= high;
        }).Select(p => p.coord).ToArray();

        var early = Candidates(25 * rows, 40 * rows);
        var middle = Candidates(40 * rows + 1, 65 * rows - 1);
        var late = Candidates(65 * rows, 80 * rows);
        // Golden Compass replaces the map with a single lane. Only the first
        // intersection could ever be reached without meeting the merchant earlier.
        bool golden = map is GoldenPathActMap || restoredGoldenPath;
        int target = golden ? 1 : TargetCount(seed);
        var choices = new List<MapCoord[]>();
        var options = new Dictionary<MapCoord, int>();

        // Bit i means there is a path to the boss visiting exactly subset i:
        // 0 = none, 1 = first only, 2 = second only, 4 = third only.
        int ComputeOptions(MapCoord first, MapCoord? second = null, MapCoord? third = null)
        {
            options.Clear();
            options[boss.coord] = 1;
            for (int i = nodes.Length - 1; i >= 0; --i)
            {
                var p = nodes[i];
                int mask = 0;
                foreach (var child in p.Children)
                    if (child.coord.row > p.coord.row)
                        mask |= options.GetValueOrDefault(child.coord);
                int visit = p.coord == first ? 1 : p.coord == second ? 2 : p.coord == third ? 4 : 0;
                options[p.coord] = mask << visit;
            }
            return options[start.coord];
        }

        // Require a complete bypass and one independent route per stop. The stops
        // themselves may be on mutually exclusive branches of the player's map.
        if (target == 3)
        {
            foreach (var a in early)
            foreach (var b in middle)
            foreach (var c in late)
                if (b.row - a.row >= 3 && c.row - b.row >= 3 && (ComputeOptions(a, b, c) & 0b10111) == 0b10111)
                    choices.Add([a, b, c]);
        }
        if (target >= 2 && choices.Count == 0)
        {
            foreach (var a in early)
            foreach (var b in late)
                if (b.row - a.row >= 4 && (ComputeOptions(a, b) & 0b0111) == 0b0111)
                    choices.Add([a, b]);
        }
        if (choices.Count == 0)
        {
            foreach (var single in early.Concat(middle).Concat(late))
                if (ComputeOptions(single) == (golden ? 0b0010 : 0b0011))
                    choices.Add([single]);
        }
        if (choices.Count == 0)
            return new([]);

        var preferred = choices.Where(route => !route.Any(nearShop.Contains)).ToList();
        if (preferred.Count > 0)
            choices = preferred;

        var hash = StringHelper.GetDeterministicHashCode(seed);
        var rng = new Rng(hash, golden ? "wandering_merchant.golden_path" : "wandering_merchant.stops");
        return new(choices[rng.NextInt(choices.Count)]);
    }

    internal static HashSet<MapCoord> Reachable(ActMap map, MapCoord? current, MapCoord[] stops)
    {
        if (current is null || current == map.StartingMapPoint.coord)
            return stops.ToHashSet();
        if (stops.Length == 0 || map.GetPoint(current.Value) is not { } start)
            return [];

        var seen = new HashSet<MapCoord> { start.coord };
        var pending = new Stack<MapPoint>();
        pending.Push(start);
        while (pending.TryPop(out var p))
            foreach (var child in p.Children)
                if (seen.Add(child.coord))
                    pending.Push(child);

        seen.IntersectWith(stops);
        return seen;
    }

    internal static HashSet<MapCoord> FirstMeetings(ActMap map, MapCoord? current, MapCoord[] stops,
        int flights = 0, IEnumerable<MapPoint>? firstSteps = null)
    {
        if (stops.Length == 0) return [];
        int lastRow = stops.Max(stop => stop.row);
        var meetings = new HashSet<MapCoord>();
        var seen = new HashSet<(MapCoord, int)>();

        void Visit(MapPoint point, int remaining, IEnumerable<MapPoint>? allowed = null)
        {
            if (meetings.Count == stops.Length || !seen.Add((point.coord, remaining))) return;
            if (Array.IndexOf(stops, point.coord) >= 0)
            {
                meetings.Add(point.coord);
                return;
            }
            if (point.coord.row >= lastRow) return;

            // The game can grant a special move now. Only unused boots carry forward.
            var steps = allowed ?? (remaining > 0 ? map.GetPointsInRow(point.coord.row + 1) : point.Children);
            foreach (var next in steps)
            {
                bool spend = remaining > 0 && !point.Children.Contains(next);
                Visit(next, spend ? remaining - 1 : remaining);
            }
        }

        if (current is null)
        {
            foreach (var start in firstSteps ?? [map.StartingMapPoint])
                Visit(start, flights);
        }
        else if (map.GetPoint(current.Value) is { } point)
            Visit(point, flights, firstSteps);

        return meetings;
    }
}
