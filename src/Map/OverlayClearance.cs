using Godot;
using MegaCrit.Sts2.Core.Map;

namespace WanderingMerchant;

// Local display measurements for v0.115.0. The same obstacles apply to the ink and to
// every possible position of the portrait, including when the player misses a stop.
internal sealed class OverlayClearance
{
    // A portrait takes the place of the numbered stall when the merchant is met.
    internal const int MarkerRadius = 22;
    private readonly Vector2[] _rooms;
    private readonly Rect2[] _icons;
    private const float RoomGap = 44.01f;
    private const float Stroke = 2.5f;

    internal OverlayClearance(Dictionary<MapCoord, Vector2> centers, IEnumerable<MapPoint> points)
    {
        _rooms = centers.Values.ToArray();
        // The legend scales the texture while the containing room pulses. Both
        // can reach 1.45 at once, with another degree of rotation on the parent.
        List<Rect2> icons = [];
        foreach (var point in points)
        {
            var room = centers[point.coord];
            // 96px texture with a slightly off-centre pivot (46,46).
            if (RoutePlanner.ProtectedRoom(point))
                icons.Add(new Rect2(room, Vector2.Zero).Grow(105));
            // The 48px quest marker scales about (4,4) relative to the room.
            if (point.Quests.Count > 0)
                icons.Add(new Rect2(room + new Vector2(1, -114), new Vector2(109, 114)));
        }
        _icons = icons.ToArray();
    }

    internal bool CoversIcon(Vector2 mouse)
    {
        foreach (var box in _icons)
            if (box.HasPoint(mouse)) return true;
        return false;
    }

    private static float DistanceSquared(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a;
        float t = a == b ? 0 : Math.Clamp((p - a).Dot(d) / d.LengthSquared(), 0, 1);
        return p.DistanceSquaredTo(a + t * d);
    }

    // Separating axes of an axis-aligned box and a line segment.
    private static bool Crosses(Vector2 a, Vector2 b, Rect2 box, float margin)
    {
        var half = box.Size * .5f + Vector2.One * margin;
        var offset = (a + b) * .5f - box.GetCenter();
        var d = (b - a) * .5f;
        return Math.Abs(offset.X) <= half.X + Math.Abs(d.X) &&
               Math.Abs(offset.Y) <= half.Y + Math.Abs(d.Y) &&
               Math.Abs(offset.Cross(d)) <= half.X * Math.Abs(d.Y) + half.Y * Math.Abs(d.X);
    }

    private static bool Overlaps(Vector2 point, Rect2 box, float radius) =>
        point.DistanceSquaredTo(point.Clamp(box.Position, box.End)) <= radius * radius;

    internal bool FitsMarker(Vector2 point) => Fits(point, MarkerRadius);

    private bool Fits(Vector2 point, float radius)
    {
        foreach (var room in _rooms)
            if (point.DistanceSquaredTo(room) < RoomGap * RoomGap) return false;
        foreach (var box in _icons)
            if (Overlaps(point, box, radius + .1f)) return false;
        return true;
    }

    internal Vector2 Stall(Vector2 room, Vector2[] row)
    {
        bool Safe(Vector2 badge)
        {
            if (!FitsMarker(badge) || (row.Length > 1 && !FitsMarker(badge + MapOverlayPath.MissedPortraitOffset)))
                return false;
            var tail = MapOverlayPath.LinkStart(room, badge);
            return !_icons.Any(box => Crosses(tail, badge, box, 1.5f));
        }

        float Space(float dx) => row.Min(p => p == room ? float.MaxValue :
            p.DistanceSquaredTo(room + new Vector2(dx, -10)));
        float side = Space(-55) > Space(55) ? -1 : 1;
        ReadOnlySpan<float> heights = [-10, 36, 26, 42, 14, 0, 50, -26, -42, -56, 60];
        ReadOnlySpan<float> offsets = [55, -55, 51, -51, 61, -61, 46, -46, 38, -38, 25, -25, 0];
        foreach (float y in heights)
        foreach (float x in offsets)
        {
            var badge = room + new Vector2(side * x, y);
            if (room.DistanceSquaredTo(badge) < 75 * 75 && Safe(badge)) return badge;
        }
        // On the Golden Path a lone room can be sandwiched between two chests.
        // Fit the badge precisely in the gap, or just outside the chests if the
        // gap is narrower than the badge itself. This lane has no missed-stop portrait.
        if (row.Length == 1)
        {
            foreach (var box in _icons)
            foreach (var y in new[] { box.Position.Y - (MarkerRadius + .2f), box.End.Y + (MarkerRadius + .2f) })
            foreach (float x in offsets)
            {
                var badge = new Vector2(room.X + x, y);
                if (room.DistanceSquaredTo(badge) < 75 * 75 && Safe(badge)) return badge;
            }
            for (int dx = 76; dx <= 156; dx += 4)
            foreach (float y in heights)
            {
                var badge = room + new Vector2(dx, y);
                if (Safe(badge)) return badge;
                badge.X -= 2 * dx;
                if (Safe(badge)) return badge;
            }
        }
        throw new InvalidOperationException("No safe position for a merchant stall.");
    }

    internal Vector2 Entrance(Vector2 edge, Vector2 next, Vector2[]? starts, Vector2[] firstRow)
    {
        bool Safe(Vector2 portrait)
        {
            if (!FitsMarker(portrait) || !Clear(portrait, next)) return false;
            foreach (var room in firstRow)
            {
                var icon = new Rect2(room - Vector2.One * 41.31f, Vector2.One * 82.62f);
                if (Overlaps(portrait, icon, 28) || Crosses(portrait, next, icon, Stroke)) return false;
            }
            if (starts == null) return true;
            foreach (var origin in starts)
            {
                // AncientMapPoint is 208 square, enlarged to 110% on hover.
                var ancient = new Rect2(origin - Vector2.One * 114.4f, Vector2.One * 228.8f);
                if (Overlaps(portrait, ancient, 28) || Crosses(portrait, next, ancient, Stroke + 8)) return false;
                // A rotated 16px player dot, with ±3px jitter on both axes, fits in radius 16.
                const int gap = MarkerRadius + 16;
                if (firstRow.Any(room => DistanceSquared(portrait, origin, room) < gap * gap))
                    return false;
            }
            return true;
        }

        if (Safe(edge)) return edge;
        // Prefer the original horizontal strip. In a narrow gap, shift it slightly
        // instead of accepting an entrance that overlaps a player's path.
        float y = starts == null ? edge.Y : starts[0].Y - 144;
        ReadOnlySpan<int> shifts = [0, 1, -1, 4, -4, 8, -8, 16, -16, 32, -32];
        foreach (int dy in shifts)
        for (int i = 0; i <= 80; i++)
        {
            float dx = ((i + 1) / 2) * (i % 2 == 0 ? 4 : -4);
            var candidate = new Vector2(next.X + dx, y + dy);
            if (Safe(candidate)) return candidate;
        }
        throw new InvalidOperationException("No safe merchant entrance.");
    }

    private bool Clear(Vector2 a, Vector2 b)
    {
        foreach (var room in _rooms)
            if (DistanceSquared(room, a, b) < RoomGap * RoomGap) return false;
        foreach (var box in _icons)
            if (Crosses(a, b, box, Stroke + .1f)) return false;
        return true;
    }

    internal Vector2[]? Connect(Vector2 a, Vector2 b, bool detour = false)
    {
        if (Clear(a, b)) return [a, b];

        // A blocked diagonal can usually cross the gap between rows.
        float middle = (a.Y + b.Y) * .5f;
        var c = new Vector2(a.X, middle);
        var d = new Vector2(b.X, middle);
        if (Clear(a, c) && Clear(d, b))
        {
            if (Clear(a, d)) return [a, d, b];
            if (Clear(c, b)) return [a, c, b];
            if (Math.Abs(c.X - d.X) >= 9 && Clear(c, d)) return [a, c, d, b];
        }

        // For tight gaps near a quest, route around the visible corners of the obstacles
        // between the two floors. Prefer fewer bends and at least one full dash per leg.
        // A stall boxed in by marks on both sides can require a turn back around a corner.
        var points = new List<Vector2> { a, b };
        // A continuous row of chests can close the entire inner corridor. Only
        // the final retry may circle either end and come back from the far side.
        float extra = detour ? 160 : 0;
        float left = detour ? float.MinValue : Math.Min(a.X, b.X) - 100;
        float right = detour ? float.MaxValue : Math.Max(a.X, b.X) + 100;
        void Add(Vector2 p)
        {
            if (p.Y <= a.Y + extra && p.Y >= b.Y - extra && p.X >= left && p.X <= right && Fits(p, Stroke))
                points.Add(p);
        }
        foreach (var room in _rooms)
        {
            if (room.Y > a.Y + 46 + extra || room.Y < b.Y - 46 - extra ||
                room.X < left - 46 || room.X > right + 46) continue;
            // The sides of this dodecagon stay outside the 44px room clearance.
            for (int i = 0; i < 12; i++) Add(room + Vector2.FromAngle(Mathf.Tau * i / 12) * 46);
        }
        foreach (var box in _icons)
        {
            var padded = box.Grow(4);
            Add(padded.Position);
            Add(padded.End);
            Add(new Vector2(padded.Position.X, padded.End.Y));
            Add(new Vector2(padded.End.X, padded.Position.Y));
        }
        var cost = Enumerable.Repeat(float.PositiveInfinity, points.Count).ToArray();
        var previous = new int[points.Count];
        var pending = new PriorityQueue<int, float>();
        cost[0] = 0;
        pending.Enqueue(0, 0);
        while (pending.TryDequeue(out int i, out float distance))
        {
            if (distance > cost[i]) continue;
            if (i == 1)
            {
                var line = new List<Vector2> { b };
                while (i != 0)
                {
                    i = previous[i];
                    line.Add(points[i]);
                }
                line.Reverse();
                return line.ToArray();
            }
            for (int j = 1; j < points.Count; j++)
            {
                if (!detour && points[j].Y > points[i].Y) continue;
                float length = points[i].DistanceTo(points[j]);
                if (length < (detour ? .01f : 9)) continue;
                float candidate = distance + length + 3;
                if (candidate >= cost[j] || !Clear(points[i], points[j])) continue;
                cost[j] = candidate;
                previous[j] = i;
                pending.Enqueue(j, candidate);
            }
        }
        return null;
    }
}
