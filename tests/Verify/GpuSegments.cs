using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using Groups = System.Collections.Generic.List<System.Collections.Generic.List<MegaCrit.Sts2.Core.Map.MapPoint[]>>;

// Verification process only. The game still chooses rooms, shuffles/prunes segments and
// repairs the map. Accelerate the pure search for groups of matching segments.
internal sealed class GpuSegments : IDisposable
{
    private const int Rows = 20, Slots = Rows * 8;
    private const int Sources = 1 + Slots, Ends = Sources + Slots;
    private const string ModuleId = "6672e056-6803-48b0-bd60-8036a84e7fbd";
    private static GpuSegments? active;
    private readonly Harmony harmony = new("wanderingmerchant.verify.gpu");
    private readonly OpenClKernel kernel;
    private readonly Func<IReadOnlyList<MapPoint>, string> key;
    private readonly Func<IEnumerable<MapPoint[]>, IReadOnlyList<MapPoint>, bool> overlaps;
    private readonly uint[] input = new uint[Ends + Slots], output = new uint[Slots * Slots];
    private readonly MapPoint?[] points = new MapPoint?[Slots];
    private readonly MapPoint[] path = new MapPoint[Rows];
    private readonly uint[] reaches = new uint[Rows];
    private long searches, dispatched, pairs;
    private readonly bool compare;

    internal GpuSegments(bool compare)
    {
        // A game update can change the private matching rules, including ordering.
        var module = typeof(MapPoint).Module;
        if (module.ModuleVersionId != Guid.Parse(ModuleId))
            throw new NotSupportedException($"GPU matching has not been validated for {module.ModuleVersionId}. Run without GPU.");
        var pruning = module.GetType("MegaCrit.Sts2.Core.Map.MapPathPruning", true)!;
        key = AccessTools.Method(pruning, "GenerateSegmentKey").CreateDelegate<Func<IReadOnlyList<MapPoint>, string>>();
        overlaps = AccessTools.Method(pruning, "AnyOverlappingSegments")
            .CreateDelegate<Func<IEnumerable<MapPoint[]>, IReadOnlyList<MapPoint>, bool>>();
        this.compare = compare;
        kernel = new OpenClKernel($"#define ROWS {Rows}\n" + Source, "match", input.Length, output.Length);
        try
        {
            active = this;
            var original = AccessTools.Method(pruning, "FindMatchingSegments");
            if (compare) harmony.Patch(original, postfix: new HarmonyMethod(typeof(GpuSegments), nameof(Compare)));
            else harmony.Patch(original, prefix: new HarmonyMethod(typeof(GpuSegments), nameof(Replace)));
            Console.WriteLine($"GPU: {kernel.DeviceName}, {(compare ? "compare with game" : "accelerated")}.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try { harmony.UnpatchAll(harmony.Id); }
        finally { active = null; kernel.Dispose(); }
    }

    internal void Summary()
    {
        if (dispatched == 0) throw new InvalidOperationException("GPU matcher was never invoked.");
        if (dispatched > searches || pairs < dispatched)
            throw new InvalidOperationException("Inconsistent GPU dispatch counts.");
        Console.WriteLine($"GPU: {searches} searches, {dispatched} dispatches, {pairs} endpoint pairs, compare={compare}.");
    }

    private static bool Replace(MapPoint __0, ref Groups __result)
    {
        __result = active!.Find(__0);
        return false;
    }

    // In comparison mode the original method always runs and supplies the game's result.
    private static void Compare(MapPoint __0, Groups __result)
    {
        var gpu = active!.Find(__0);
        if (gpu.Count != __result.Count || gpu.Where((group, i) =>
                group.Count != __result[i].Count || group.Where((segment, j) =>
                    !segment.SequenceEqual(__result[i][j], ReferenceEqualityComparer.Instance)).Any()).Any())
            throw new InvalidOperationException($"GPU segment mismatch on search {active.searches}: " +
                $"game returned {__result.Count} groups, GPU returned {gpu.Count}.");
    }

    // Each row has at most eight columns. A slot packs the room type and a child bitset.
    // Keep only nodes on complete paths to the first boss, including at A10.
    private bool Encode(MapPoint point)
    {
        var c = point.coord;
        if ((uint)c.row >= Rows || (uint)c.col >= 8) throw new InvalidOperationException($"Unexpected point {c}");
        int slot = c.row * 8 + c.col;
        if (points[slot] is { } seen)
        {
            if (!ReferenceEquals(point, seen)) throw new InvalidOperationException($"Duplicate point {c}");
            return input[1 + slot] != 0;
        }
        points[slot] = point;
        uint children = 0;
        if (point.PointType != MapPointType.Boss)
        {
            foreach (var child in point.Children)
            {
                if (child.coord.row != c.row + 1) throw new InvalidOperationException($"Non-layered edge at {c}");
                if (Encode(child)) children |= 1u << child.coord.col;
            }
            if (children == 0) return false;
        }
        input[1 + slot] = ((uint)point.PointType << 8) | children;
        return true;
    }

    private Groups Find(MapPoint root)
    {
        searches++;
        Array.Clear(points);
        Array.Clear(input, 0, 1 + Slots);
        if (!Encode(root)) return [];
        int sources = 0, ends = 0;
        for (int i = 0; i < Slots; i++)
        {
            if (input[1 + i] == 0) continue;
            var point = points[i]!;
            if (point.coord.row == 0 || point.Children.Count > 1) input[Sources + sources++] = (uint)i;
            if (point.parents.Count >= 2) input[Ends + ends++] = (uint)i;
        }
        if (sources == 0 || ends == 0) return [];
        input[0] = (uint)ends;
        int count = sources * ends;
        kernel.Run(input.AsSpan(0, Ends + ends), output.AsSpan(0, count), count);
        dispatched++;
        pairs += count;
        var groups = new SortedDictionary<string, List<MapPoint[]>>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            if (output[i] == 0) continue;
            int start = (int)input[Sources + i / ends], end = (int)input[Ends + i % ends];
            // For a positive endpoint pair, replay ALL its segments in child order. An
            // earlier segment can block two later alternatives that are mutually disjoint.
            // Other prefixes/suffixes only repeat the same candidates and cannot alter
            // the greedy overlap filter. Preserve the game's keys and ordinal ordering.
            reaches[end / 8] = 1u << (end % 8);
            for (int row = end / 8 - 1; row > start / 8; row--)
            {
                uint mask = 0;
                for (int col = 0; col < 8; col++)
                    if ((input[1 + row * 8 + col] & reaches[row + 1]) != 0) mask |= 1u << col;
                reaches[row] = mask;
            }
            Collect(points[start]!, end / 8, 0, groups);
        }
        return groups.Values.Where(list => list.Count > 1).ToList();
    }

    private void Collect(MapPoint point, int endRow, int depth, SortedDictionary<string, List<MapPoint[]>> groups)
    {
        path[depth] = point;
        if (point.coord.row == endRow)
        {
            var segment = path[..(depth + 1)];
            var id = key(segment);
            if (!groups.TryGetValue(id, out var group)) groups.Add(id, [segment]);
            else if (!overlaps(group, segment)) group.Add(segment);
            return;
        }
        foreach (var child in point.Children)
            if ((reaches[child.coord.row] & (1u << child.coord.col)) != 0)
                Collect(child, endRow, depth + 1, groups);
    }

    // One work item per (fork, merge). Each bit represents a pair of columns on
    // the current row. The two paths must have identical room types and remain
    // disjoint until they reach the merge. Only exact integer operations are used.
    private const string Source = """
        __kernel void match(__global const uint* data, __global uint* result) {
            uint id = get_global_id(0), ends = data[0];
            __global const uint* nodes = data + 1;
            uint a = nodes[ROWS * 8 + id / ends];
            uint b = nodes[ROWS * 16 + id % ends];
            result[id] = 0;
            if ((b >> 3) < (a >> 3) + 2) return;
            ulong frontier = 1UL << (9 * (a & 7));
            for (uint row = a >> 3; frontier; ++row) {
                ulong next = 0;
                while (frontier) {
                    uint bit = 63 - clz(frontier);
                    frontier ^= 1UL << bit;
                    uint left = nodes[8 * row + (bit >> 3)] & 255;
                    uint right = nodes[8 * row + (bit & 7)] & 255;
                    if (row + 1 == (b >> 3)) {
                        if (left & right & (1u << (b & 7))) { result[id] = 1; return; }
                        continue;
                    }
                    for (uint x = left; x; x &= x - 1) {
                        uint u = 31 - clz(x & -x);
                        for (uint y = right; y; y &= y - 1) {
                            uint v = 31 - clz(y & -y);
                            if (u == v) continue;
                            uint offset = 8 * (row + 1);
                            if ((nodes[offset + u] >> 8) == (nodes[offset + v] >> 8))
                                next |= 1UL << (8 * u + v);
                        }
                    }
                }
                frontier = next;
            }
        }
        """;
}
