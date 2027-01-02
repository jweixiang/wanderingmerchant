using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace WanderingMerchant;

[HarmonyPatch(typeof(NMapScreen))]
internal static class MapOverlay
{
    private const string LayerName = "WanderingMerchantRoute";
    private const int MarkerRadius = OverlayClearance.MarkerRadius;
    private static readonly Lazy<Texture2D?> Portrait = new(LoadPortrait);
    private static readonly Color Ink = new("39251e");
    private static readonly Color Gold = new("ffd277");
    private static readonly Color Dim = new("b6afa4");
    private static readonly Color Red = new("9b3d2a");

    // SetMap clears the point container, then refreshes its visuals if visible.
    [HarmonyPostfix, HarmonyPatch(nameof(NMapScreen.Open))]
    private static void OnOpen(NMapScreen __instance) => Refresh(__instance);

    [HarmonyPostfix, HarmonyPatch(nameof(NMapScreen.RefreshAllPointVisuals))]
    private static void OnPointsChanged(NMapScreen __instance) => Refresh(__instance);

    internal static void Refresh(NMapScreen screen)
    {
        try
        {
            if (!screen.IsOpen || screen.GetNodeOrNull<Control>("TheMap/Points") is not { } points)
                return;

            if (points.GetNodeOrNull<Node2D>(LayerName) is { } old)
            {
                points.RemoveChild(old);
                old.QueueFree();
            }

            if (Journey.GetDisplay() is not { Stops.Length: > 0 } data) return;

            // Use the game's line endpoints, in the same scrolling, scaling and fading parent.
            var nodes = points.GetChildren().OfType<NMapPoint>().Where(p => !p.IsQueuedForDeletion()).ToArray();
            var centers = nodes.ToDictionary(p => p.Point.coord, p => p.Position + p.PivotOffset);
            if (!data.Stops.All(centers.ContainsKey)) return;

            var markers = nodes.Where(p => p.Point.Quests.Count > 0).Select(p => p.Point.coord).ToHashSet();
            var path = MapOverlayPath.Build(data, centers, nodes.Select(n => n.Point));
            var font = screen.GetNodeOrNull<Label>("MapLegend/Header")?.GetThemeFont("font")
                ?? ThemeDB.FallbackFont;
            var layer = new Node2D { Name = LayerName };
            points.AddChild(layer);
            Attach(screen, layer, font, data, path, centers, nodes, markers);
        }
        catch (Exception e)
        {
            ModLog.Warn($"Cannot display the merchant route: {e.Message}");
        }
    }

    internal static (int Row, Vector2 Center) MerchantPosition(MapDisplay data, MapOverlayPath path)
    {
        int row = data.Met?.row ?? data.Current?.row ?? 0;
        var center = path.Positions[row];
        // Keep the grey stall visible underneath the portrait when bypassing a stop.
        if (data.Met == null && data.Stops.Any(c => c.row == row))
            center += MapOverlayPath.MissedPortraitOffset;
        return (row, center);
    }

    internal static (int Row, Vector2 Center)? HitTest(MapDisplay data, MapOverlayPath path,
        Dictionary<MapCoord, Vector2> centers, (int Row, Vector2 Center) marker, Vector2 mouse, DrawingMode mode)
    {
        if (mode != DrawingMode.None || path.CoversIcon(mouse)) return null;

        // The merchant is drawn on top. The exposed part of a missed stall still has its own anchor.
        float distanceSquared = mouse.DistanceSquaredTo(marker.Center);
        if (distanceSquared <= MarkerRadius * MarkerRadius) return marker;
        foreach (var stop in data.Stops)
        {
            var badge = path.Positions[stop.row];
            if (mouse.DistanceSquaredTo(badge) < 28 * 28 || mouse.DistanceSquaredTo(centers[stop]) < 38 * 38)
                return (stop.row, badge);
        }
        // Do not extend the portrait's hover margin into an unrelated room's input area.
        if (distanceSquared >= 28 * 28) return null;
        foreach (var room in centers.Values)
            if (Math.Abs(room.X - mouse.X) <= 28 && Math.Abs(room.Y - mouse.Y) <= 28) return null;
        return marker;
    }

    private static void Attach(NMapScreen screen, Node2D layer, Font font, MapDisplay data, MapOverlayPath path,
        Dictionary<MapCoord, Vector2> centers, NMapPoint[] nodes, HashSet<MapCoord> markers)
    {
        var marker = MerchantPosition(data, path);
        int lastReachable = data.Reachable.Select(c => c.row).DefaultIfEmpty(0).Max();
        (int Row, Vector2 Center)? hovered = null;

        // Node2D has no GUI hitbox. Check only the visible badges and their room icons.
        var timer = new Godot.Timer { WaitTime = 0.08, Autostart = true };
        timer.Timeout += () =>
        {
            // Point anchors move when the viewport changes. Quests can also appear or
            // disappear without a new map. Rebuild the route and its hit targets together.
            if (screen.IsOpen && layer.IsVisibleInTree())
            {
                foreach (var node in nodes)
                {
                    if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion() ||
                        !centers[node.Point.coord].IsEqualApprox(node.Position + node.PivotOffset) ||
                        markers.Contains(node.Point.coord) != (node.Point.Quests.Count > 0))
                    {
                        Refresh(screen);
                        return;
                    }
                }
            }
            var hit = screen.IsOpen && layer.IsVisibleInTree() && !MerchantTutorial.IsShowing
                ? HitTest(data, path, centers, marker, layer.GetLocalMousePosition(), screen.Drawings.GetLocalDrawingMode())
                : null;
            if (hovered == hit) return;
            hovered = hit;
            layer.QueueRedraw();
        };
        layer.AddChild(timer);

        // Both the map and its tutorial use exactly the same marker geometry.
        void DrawRoute(Node2D canvas)
        {
            foreach (var leg in path.Legs)
            {
                bool active = leg.Row > marker.Row && leg.Row <= lastReachable;
                canvas.DrawDashedLine(leg.From, leg.To, new Color(Ink, active ? 0.9f : 0.45f), 5, 9, true, true);
                canvas.DrawDashedLine(leg.From, leg.To, active ? Gold : Dim, 2.5f, 9, true, true);
            }
            for (int i = 0; i < data.Stops.Length; i++)
            {
                var stop = data.Stops[i];
                var badge = path.Positions[stop.row];
                var room = centers[stop];
                bool reachable = data.Reachable.Contains(stop);
                canvas.DrawLine(MapOverlayPath.LinkStart(room, badge), badge, Ink, 3, true);
                if (data.Met == null) DrawShop(canvas, font, badge, i + 1, reachable);
            }
            DrawPortrait(canvas, marker.Center);
        }

        layer.Draw += () =>
        {
            DrawRoute(layer);
            if (hovered is { } target)
                DrawHint(layer, font, target.Center, Hint(data, target.Row));
        };
        MerchantTutorial.WatchMap(screen, layer, data, path, nodes, DrawRoute);
        layer.QueueRedraw();
    }

    internal static string[] Hint(MapDisplay data, int row)
    {
        if (data.Met != null)
            return [I18n.Text("旅行商人 · 本幕已相遇", "Merchant · Already met this act"),
                I18n.Text("本幕其余站点已取消，房间照常进行。", "All later stops are cancelled. Other rooms play normally.")];

        int index = Array.FindIndex(data.Stops, c => c.row == row);
        int distance = row - (data.Current?.row ?? 0);
        string title = I18n.Text("游商在此", "Merchant here");
        if (index >= 0)
        {
            string state = distance <= 0 ? I18n.Text("已错过", "Missed")
                : !data.Reachable.Contains(data.Stops[index]) ? I18n.Text("无法在此相遇", "No meeting here")
                : I18n.Text($"还需 {distance} 层", distance == 1 ? "1 floor away" : $"{distance} floors away");
            if (data.RequiresCrossing?.Contains(data.Stops[index]) == true)
                state += I18n.Text(" · 需跨线", " · Off-path move required");
            title = I18n.Text($"游商 · 第 {index + 1} 站", $"Merchant · Stop {index + 1}") + " · " + state;
        }
        return [title, I18n.Text("首次到站直接进入游商房，跳过原房间。", "Your first stop becomes a merchant room."),
            I18n.Text("其余站点取消。虚线仅供游商通行。", "Later stops are cancelled. Only the merchant uses the dashed path.")];
    }

    private static void DrawShop(Node2D layer, Font font, Vector2 p, int number, bool reachable)
    {
        Color fill = reachable ? Gold : Dim;
        Color edge = reachable ? Ink : new Color("5e5954");
        layer.DrawCircle(p, MarkerRadius, edge, true, -1, true);
        layer.DrawCircle(p, 19, fill, true, -1, true);
        for (int i = -2; i <= 2; i++)
        {
            var stripe = p + new Vector2(i * 6, -7);
            var color = i % 2 == 0 ? (reachable ? Red : edge) : fill;
            layer.DrawRect(new Rect2(stripe.X - 3, stripe.Y - 7, 6, 7), color);
            layer.DrawCircle(stripe, 3, color, true, -1, true);
        }
        layer.DrawString(font, p + new Vector2(-15, 14), number.ToString(), HorizontalAlignment.Center, 30, 19, edge);
    }

    private static Texture2D? LoadPortrait()
    {
        using var stream = typeof(MapOverlay).Assembly.GetManifestResourceStream("MerchantPortrait.svg");
        using var reader = stream == null ? null : new StreamReader(stream);
        using var image = new Image();
        if (reader == null || image.LoadSvgFromString(reader.ReadToEnd(), 3) != Error.Ok)
        {
            ModLog.Warn("Could not load the merchant portrait. Drawing a simplified mask.");
            return null;
        }
        image.Resize(MarkerRadius * 2, MarkerRadius * 2, Image.Interpolation.Lanczos);
        return ImageTexture.CreateFromImage(image);
    }

    private static void DrawPortrait(Node2D layer, Vector2 p)
    {
        if (Portrait.Value is { } portrait)
        {
            var radius = Vector2.One * MarkerRadius;
            layer.DrawTextureRect(portrait, new Rect2(p - radius, radius * 2), false);
            return;
        }

        layer.DrawCircle(p, MarkerRadius, Ink, true, -1, true);
        layer.DrawCircle(p, 19, new Color("304fbb"), true, -1, true);
        layer.DrawCircle(p, 13, new Color("ffe7a5"), true, -1, true);
        layer.DrawArc(p, 8, 2.5f, 4.6f, 12, new Color("49aaba"), 5, true);
        layer.DrawArc(p, 8, -.7f, 1.2f, 12, Red, 3, true);
    }

    private static void DrawHint(Node2D layer, Font font, Vector2 point, string[] lines)
    {
        const int size = 18;
        float height = font.GetHeight(size);
        var box = new Vector2(lines.Max(t => font.GetStringSize(t, fontSize: size).X) + 26, height * lines.Length + 16);
        var local = layer.GetGlobalTransformWithCanvas().AffineInverse();
        var view = local * layer.GetViewportRect();
        float x = Mathf.Clamp(point.X - box.X * 0.5f, view.Position.X + 8, view.End.X - box.X - 8);
        float y = point.Y - box.Y - 44;
        if (y < view.Position.Y + 96) y = point.Y + 44;
        var rect = new Rect2(new Vector2(x, y), box);
        layer.DrawRect(rect, Ink);
        layer.DrawRect(rect, Gold, false, 1.5f);
        for (int i = 0; i < lines.Length; i++)
            layer.DrawString(font, rect.Position + new Vector2(13, 8 + font.GetAscent(size) + i * height),
                lines[i], fontSize: size, modulate: i == 0 ? Gold : Colors.AntiqueWhite);
    }
}

