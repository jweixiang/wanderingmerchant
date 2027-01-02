using System.Collections;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using WanderingMerchant;

internal static partial class Program
{
    // Both layout record types are internal to the game. Use its actual jitter and spacing,
    // including the compressed final act at A10, without creating any Godot nodes.
    private static class OverlayLayout
    {
        private static readonly MethodInfo Layout = AccessTools.Method(typeof(NMapScreen), "LayOutPoints");
        private static readonly Func<Vector2, Vector2, Vector2> Anchor =
            AccessTools.Method(typeof(NMapScreen), "ToCenterAnchoredPosition").CreateDelegate<Func<Vector2, Vector2, Vector2>>();
        private static readonly Type Size = Layout.GetParameters()[3].ParameterType.GenericTypeArguments[1];
        private static readonly Type Sizes = typeof(Dictionary<,>).MakeGenericType(typeof(MapCoord), Size);
        private static readonly Vector2 Pivot = new(28, 28);
        private static readonly object Normal = Activator.CreateInstance(Size, 56f, Pivot)!;
        private static readonly PropertyInfo Grid = AccessTools.Property(Layout.ReturnType, "GridPointPositions");
        private static readonly PropertyInfo Origin = AccessTools.Property(Layout.ReturnType, "StartingPointPosition");

        internal static Dictionary<MapCoord, Vector2> Centers(RunState run, MapPoint[] points, Vector2 size)
        {
            var map = run.Map!;
            var sizes = (IDictionary)Activator.CreateInstance(Sizes, points.Length)!;
            foreach (var p in points) sizes.Add(p.coord, Normal);
            var layout = Layout.Invoke(null, [map, (ulong)run.Rng.Seed, run.CurrentActIndex, sizes])!;
            var grid = (IReadOnlyDictionary<MapCoord, Vector2>)Grid.GetValue(layout)!;
            // SetMap places the start before attaching it to the centred container.
            // The regular points are already attached when it converts their positions.
            var result = grid.ToDictionary(p => p.Key, p => Anchor(p.Value, size) + Pivot);
            var start = map.StartingMapPoint;
            var pivot = start.PointType == MapPointType.Ancient ? new Vector2(104, 104) : Pivot;
            result.Add(start.coord, (Vector2)Origin.GetValue(layout)! + size * .5f + pivot);
            return result;
        }
    }

    private static void CheckOverlay(MapPoint[] points, MapCoord[] stops, string label, RunState run,
        Vector2? size = null)
    {
        var map = run.Map!;
        var data = Journey.GetDisplay()!;
        var mock = map is MockCraftedActMap;
        var centers = mock ? points.ToDictionary(p => p.coord, p => new Vector2(p.coord.col * 150, -p.coord.row * 145))
            : OverlayLayout.Centers(run, points, size ?? new Vector2(1920, 1080));
        // Derive the bounds independently from the scene's offsets and pivots.
        // The legend highlights a child while its travelable parent is still pulsing.
        static Rect2 Bounds(Vector2 corner, float side, Vector2 pivot)
        {
            var bounds = new Rect2(corner, Vector2.One * side);
            foreach (var p in new[] { corner, corner + Vector2.Right * side,
                corner + Vector2.Down * side, corner + Vector2.One * side })
            {
                var peak = 1.45f * (pivot + 1.45f * (p - pivot));
                bounds = bounds.Expand(peak).Expand(peak.Rotated(Mathf.DegToRad(1)));
            }
            return bounds;
        }
        var texture = Bounds(new(-48, -48), 96, new(-2, -2));
        var quest = Bounds(new(4, -52), 48, new(4, 4));
        List<(MapCoord Coord, Rect2 Box)> icons = [];
        foreach (var p in points)
        {
            if (p.PointType == MapPointType.Treasure ||
                p.PointType == MapPointType.RestSite && p.Children.Contains(map.BossMapPoint))
                icons.Add((p.coord, new Rect2(centers[p.coord] + texture.Position, texture.Size)));
            if (p.Quests.Count > 0)
                icons.Add((p.coord, new Rect2(centers[p.coord] + quest.Position, quest.Size)));
        }
        var trail = MapOverlayPath.Build(data, centers, points);
        foreach (var (coord, box) in icons)
            Check(trail.CoversIcon(box.Position) && trail.CoversIcon(box.End),
                $"{label}: missing peak icon protection at {coord}");
        int last = stops[^1].row;
        Check(trail.Positions.Count == last + 1 && Enumerable.Range(0, last + 1).All(trail.Positions.ContainsKey),
            $"{label}: missing floor on merchant trail");

        void CheckDisc(Vector2 center, float radius, string item)
        {
            foreach (var (coord, room) in centers)
                if (center.DistanceSquaredTo(room) < 44 * 44)
                    throw new InvalidOperationException($"{label}: {item} too close to room {coord}");
            foreach (var (coord, box) in icons)
                if (!DiscClears(center, radius, box))
                    throw new InvalidOperationException($"{label}: {item} overlaps marker at {coord}");
        }

        int index = 0;
        for (int row = 0; row <= last; row++)
        {
            if (row > 0)
            {
                var cursor = trail.Positions[row - 1];
                int first = index;
                while (index < trail.Legs.Count && trail.Legs[index].Row == row)
                {
                    var (_, from, to) = trail.Legs[index++];
                    Check(from == cursor && from != to && from.IsFinite() && to.IsFinite(), $"{label}: broken leg on floor {row}");
                    foreach (var (coord, room) in centers)
                        if (SegmentDistanceSquared(room, from, to) < 44 * 44)
                            throw new InvalidOperationException($"{label}: leg on floor {row} crosses room {coord}");
                    foreach (var (coord, box) in icons)
                        if (!StrokeClears(from, to, 2.5f, box))
                            throw new InvalidOperationException($"{label}: dashed line on floor {row} crosses marker at {coord}");
                    cursor = to;
                }
                Check(index > first && cursor == trail.Positions[row], $"{label}: trail missed floor {row}");
            }

            if (stops.Any(s => s.row == row)) continue;
            var moving = (data.Current?.row ?? 0) == row ? data : data with
            {
                Current = row == 0 ? null : points.First(p => p.coord.row == row).coord
            };
            var portrait = MapOverlay.MerchantPosition(moving, trail);
            Check(portrait == (row, trail.Positions[row]), $"{label}: misplaced portrait on floor {row}");
            CheckDisc(portrait.Center, OverlayClearance.MarkerRadius, $"portrait on floor {row}");
            Check(MapOverlay.HitTest(moving, trail, centers, portrait, portrait.Center, DrawingMode.None) == portrait &&
                MapOverlay.HitTest(moving, trail, centers, portrait, portrait.Center, DrawingMode.Drawing) == null &&
                MapOverlay.HitTest(moving, trail, centers, portrait, portrait.Center, DrawingMode.Erasing) == null,
                $"{label}: wrong portrait hover on floor {row}");
            if (row == 0 && !mock) CheckEntrance(map.StartingMapPoint, moving, trail, centers, label);
        }
        Check(index == trail.Legs.Count, $"{label}: extra legs after final stop");

        foreach (var stop in stops)
        {
            var badge = trail.Positions[stop.row];
            var room = centers[stop];
            CheckDisc(badge, 22, $"stall at {stop}");
            bool betweenChests = points.Count(p => p.coord.row == stop.row) == 1 &&
                map.GetPoint(stop.col, stop.row - 1)?.PointType == MapPointType.Treasure &&
                map.GetPoint(stop.col, stop.row + 1)?.PointType == MapPointType.Treasure;
            float maxDistance = betweenChests ? 168 : 75;
            Check(badge.DistanceSquaredTo(room) < maxDistance * maxDistance, $"{label}: badge too far from {stop}");
            var link = MapOverlayPath.LinkStart(room, badge);
            Check(link.DistanceTo(room) <= 52.01f && link.DistanceTo(badge) < room.DistanceTo(badge),
                $"{label}: missing stall link at {stop}");
            foreach (var (coord, box) in icons)
                if (!StrokeClears(link, badge, 1.5f, box))
                    throw new InvalidOperationException($"{label}: stall link at {stop} crosses marker at {coord}");

            var met = new MapDisplay([stop], stop, 3, [], stop);
            var parked = MapOverlayPath.Build(met, centers, points);
            Check(parked.Positions.Count == 1 && parked.Legs.Count == 0 &&
                parked.Positions.TryGetValue(stop.row, out var position) && position == badge,
                $"{label}: merchant did not stay at {stop}");
            var resting = MapOverlay.MerchantPosition(met, parked);
            Check(resting == (stop.row, badge), $"{label}: parked portrait moved at {stop}");
            CheckDisc(resting.Center, OverlayClearance.MarkerRadius, $"parked portrait at {stop}");
            Check(MapOverlay.HitTest(met, parked, centers, resting, badge, DrawingMode.None) == resting &&
                MapOverlay.HitTest(met, parked, centers, resting, badge, DrawingMode.Drawing) == null &&
                MapOverlay.HitTest(met, parked, centers, resting, badge, DrawingMode.Erasing) == null,
                $"{label}: wrong parked portrait hover at {stop}");

            // Golden Compass has no parallel lane, so a missed-stop portrait cannot occur.
            var bypass = points.FirstOrDefault(p => p.coord.row == stop.row && p.coord != stop);
            if (bypass == null) continue;
            var missed = data with { Current = bypass.coord, Reachable = [] };
            var portrait = MapOverlay.MerchantPosition(missed, trail);
            Check(portrait.Row == stop.row && portrait.Center.DistanceTo(badge) > OverlayClearance.MarkerRadius,
                $"{label}: portrait obscures missed stop {stop}");
            CheckDisc(portrait.Center, OverlayClearance.MarkerRadius, $"missed portrait at {stop}");
            var mouse = portrait.Center + new Vector2(0, -10);
            Check(MapOverlay.HitTest(missed, trail, centers, portrait, mouse, DrawingMode.None) == portrait,
                $"{label}: missed portrait hover at {stop}");
            Check(MapOverlay.HitTest(missed, trail, centers, portrait, badge, DrawingMode.None) == (stop.row, badge) &&
                MapOverlay.HitTest(missed, trail, centers, portrait, room, DrawingMode.None) == (stop.row, badge),
                $"{label}: lost badge or room hover at {stop}");
            Check(MapOverlay.HitTest(missed, trail, centers, portrait, mouse, DrawingMode.Drawing) == null &&
                MapOverlay.HitTest(missed, trail, centers, portrait, room, DrawingMode.Erasing) == null,
                $"{label}: drawing tools showed a hint at {stop}");
        }
    }

    private static void CheckEntrance(MapPoint start, MapDisplay data, MapOverlayPath trail,
        Dictionary<MapCoord, Vector2> centers, string label)
    {
        var portrait = MapOverlay.MerchantPosition(data, trail);
        var origin = centers[start.coord];
        float half = start.PointType == MapPointType.Ancient ? 104 * 1.1f : 28 * 1.45f;
        var hover = new Rect2(origin, Vector2.Zero).Grow(half);
        Check(DiscClears(portrait.Center, OverlayClearance.MarkerRadius, hover), $"{label}: portrait overlaps hovered start");
        var nearest = portrait.Center.Clamp(hover.Position, hover.End);
        Check(DiscClears(portrait.Center, 28, hover) &&
            MapOverlay.HitTest(data, trail, centers, portrait, nearest, DrawingMode.None) == null,
            $"{label}: entrance hint overlaps hovered start");
        foreach (var leg in trail.Legs)
            if (!StrokeClears(leg.From, leg.To, 2.5f, hover))
                throw new InvalidOperationException($"{label}: leg on floor {leg.Row} overlaps hovered start");

        foreach (var child in start.Children)
        {
            var room = centers[child.coord];
            // 56px rooms can grow to 145% and rotate by one degree on hover.
            var icon = new Rect2(room, Vector2.Zero).Grow(41.31f);
            Check(DiscClears(portrait.Center, 28, icon), $"{label}: entrance hint overlaps hovered room {child.coord}");
            foreach (var leg in trail.Legs)
                if (leg.Row == 1 && !StrokeClears(leg.From, leg.To, 2.5f, icon))
                    throw new InvalidOperationException($"{label}: first leg overlaps hovered room {child.coord}");
            // Keep the full portrait clear of rotated and jittered player dots.
            const int gap = OverlayClearance.MarkerRadius + 16;
            Check(SegmentDistanceSquared(portrait.Center, origin, room) >= gap * gap,
                $"{label}: portrait overlaps player path to {child.coord}");
        }
    }

    private static bool DiscClears(Vector2 p, float radius, Rect2 box) =>
        p.DistanceSquaredTo(p.Clamp(box.Position, box.End)) >= radius * radius;

    private static float SegmentDistanceSquared(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a;
        float t = Math.Clamp((p - a).Dot(d) / d.LengthSquared(), 0, 1);
        return p.DistanceSquaredTo(a + t * d);
    }

    // Independent distance check. Reject crossings on the two box axes and the segment
    // normal, then test endpoint-to-box and corner-to-segment distances for the stroke.
    private static bool StrokeClears(Vector2 a, Vector2 b, float radius, Rect2 box)
    {
        var lo = box.Position;
        var hi = box.End;
        var min = a.Min(b);
        var max = a.Max(b);
        if (max.X <= lo.X - radius || max.Y <= lo.Y - radius || min.X >= hi.X + radius || min.Y >= hi.Y + radius)
            return true;
        var normal = (b - a).Orthogonal();
        if (max.X >= lo.X && max.Y >= lo.Y && min.X <= hi.X && min.Y <= hi.Y &&
            Math.Abs(normal.Dot(box.GetCenter() - a)) <= .5f * normal.Abs().Dot(box.Size))
            return false;
        float r2 = radius * radius;
        return DiscClears(a, radius, box) && DiscClears(b, radius, box) &&
            SegmentDistanceSquared(lo, a, b) >= r2 && SegmentDistanceSquared(hi, a, b) >= r2 &&
            SegmentDistanceSquared(new(lo.X, hi.Y), a, b) >= r2 && SegmentDistanceSquared(new(hi.X, lo.Y), a, b) >= r2;
    }
}
