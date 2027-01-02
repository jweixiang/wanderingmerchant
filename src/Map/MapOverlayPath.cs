using Godot;
using MegaCrit.Sts2.Core.Map;

namespace WanderingMerchant;

// All positions are local to TheMap/Points. Never add points or edges to the game's map.
internal sealed class MapOverlayPath
{
    internal static readonly Vector2 MissedPortraitOffset = new(16, -24);
    internal Dictionary<int, Vector2> Positions { get; } = [];
    internal List<(int Row, Vector2 From, Vector2 To)> Legs { get; } = [];
    private readonly OverlayClearance _layout;

    private MapOverlayPath(OverlayClearance layout) => _layout = layout;
    internal bool CoversIcon(Vector2 mouse) => _layout.CoversIcon(mouse);

    // Only an outboard single-lane badge can lie beyond the normal 75px range.
    // Start its link at the edge of the texture, clear of the adjacent chests.
    internal static Vector2 LinkStart(Vector2 room, Vector2 badge) =>
        room + room.DirectionTo(badge) * (room.DistanceSquaredTo(badge) > 75 * 75 ? 52 : 32);

    internal static MapOverlayPath Build(MapDisplay data, Dictionary<MapCoord, Vector2> centers,
        IEnumerable<MapPoint> points)
    {
        var layout = new OverlayClearance(centers, points);
        var path = new MapOverlayPath(layout);
        if (data.Stops.Length == 0) return path;
        var rows = centers.GroupBy(p => p.Key.row)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Value).ToArray());
        var positions = path.Positions;
        foreach (var stop in data.Stops)
            positions[stop.row] = layout.Stall(centers[stop], rows[stop.row]);
        if (data.Met != null) return path;

        int last = data.Stops[^1].row;
        var floor = centers.Where(p => p.Key.row > 0 && p.Key.row <= last).Select(p => p.Value.X).ToArray();
        float left = floor.Min() - 84, right = floor.Max() + 84;
        float edge = positions[data.Stops[0].row].X < (left + right) / 2 ? left : right;
        positions[0] = new Vector2(edge, rows[1].Average(p => p.Y) + 140);

        // Every intermediate point doubles as the portrait's position when the player reaches that floor.
        int start = 0;
        foreach (var stop in data.Stops)
        {
            for (int r = start + 1; r < stop.row; r++)
            {
                float t = (float)(r - start) / (stop.row - start);
                float target = Mathf.Lerp(positions[start].X, positions[stop.row].X, t);
                var gaps = rows[r].SelectMany(p => new[] { p.X - 62, p.X + 62 }).Append(target);
                float x = gaps.Where(x => rows[r].All(p => Math.Abs(p.X - x) >= 61))
                    .MinBy(x => Math.Abs(x - target));
                var point = new Vector2(x, rows[r].Average(p => p.Y));
                positions[r] = Alternatives(point).First(layout.FitsMarker);
            }
            start = stop.row;
        }

        IEnumerable<Vector2> Alternatives(Vector2 initial)
        {
            yield return initial;
            // Even a full row of enlarged chests must leave room at either edge.
            for (int dx = 4; dx <= right - left + 84; dx += 4)
            {
                if (initial.X - dx >= left - 56) yield return initial - new Vector2(dx, 0);
                if (initial.X + dx <= right + 56) yield return initial + new Vector2(dx, 0);
            }
        }

        // A marked room can close a gap on one side of a waypoint. Only move a waypoint
        // if we can still reach both neighbours. The stalls stay fixed even after meeting.
        var lines = new Vector2[last + 1][];
        for (int r = 2; r <= last; r++)
        {
            if (layout.Connect(positions[r - 1], positions[r]) is { } route)
            {
                lines[r] = route;
                continue;
            }
            if (!MoveWaypoint(r - 1) && !MoveWaypoint(r))
                lines[r] = layout.Connect(positions[r - 1], positions[r], detour: true)
                    ?? throw new InvalidOperationException($"No safe merchant route to row {r}.");
        }

        bool MoveWaypoint(int row)
        {
            if (data.Stops.Any(stop => stop.row == row)) return false;
            foreach (var point in Alternatives(positions[row]).Skip(1))
            {
                if (!layout.FitsMarker(point)) continue;
                var before = row > 1 ? layout.Connect(positions[row - 1], point) : null;
                if (row > 1 && before == null) continue;
                if (layout.Connect(point, positions[row + 1]) is not { } after) continue;
                positions[row] = point;
                if (before != null) lines[row] = before;
                lines[row + 1] = after;
                return true;
            }
            return false;
        }

        positions[0] = layout.Entrance(positions[0], positions[1], rows.GetValueOrDefault(0), rows[1]);
        lines[1] = [positions[0], positions[1]];
        for (int r = 1; r <= last; r++)
        {
            var line = lines[r];
            for (int i = 1; i < line.Length; i++)
                path.Legs.Add((r, line[i - 1], line[i]));
        }
        return path;
    }
}
