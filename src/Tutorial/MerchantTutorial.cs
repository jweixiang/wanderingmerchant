using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Ftue;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace WanderingMerchant;

// Let the game handle focus, hotkeys and the dimmer, but never complete a vanilla FTUE.
internal sealed partial class MerchantTutorial : NFtue
{
    protected override string? SeenOnShowId => null;
    internal static bool IsShowing => NModalContainer.Instance?.OpenModal is MerchantTutorial;

    internal static void WatchMap(NMapScreen map, Node2D layer, MapDisplay data, MapOverlayPath path,
        NMapPoint[] points, Action<Node2D> drawRoute)
    {
        if (data.Met != null || data.Reachable.Count == 0 || TutorialProgress.Current >= TutorialStep.Shop) return;
        var stop = data.Stops.First(data.Reachable.Contains);
        var badge = path.Positions[stop.row];
        var room = points.First(p => p.Point.coord == stop);
        Watch(layer, map, () => map.IsOpen && !map.IsTraveling && ActAnimation(map) == null &&
                !InputDisabled(map) && map.Drawings.GetLocalDrawingMode() == DrawingMode.None,
            () => TutorialProgress.Current switch
            {
                TutorialStep.Welcome => Welcome(),
                TutorialStep.Map => MapTip(map, layer, badge, MapOverlay.MerchantPosition(data, path).Center, room, drawRoute),
                _ => null
            });
    }

    internal static void WatchShop(NBlitzMerchantRoom shop)
    {
        if (TutorialProgress.Current != TutorialStep.Shop) return;
        // A player who opened the shelf during the room transition already
        // found the merchant. Don't ask them to do it again on their way out.
        shop.Inventory.InventoryClosed += () => TutorialProgress.Set(TutorialStep.Done);
        Watch(shop, shop, () => !shop.Inventory.IsOpen && shop.MerchantButton.IsEnabled,
            () => TutorialProgress.Current == TutorialStep.Shop ? ShopTip(shop) : null);
    }

    // Only poll pending steps, on the lifetime of the actual route or shop. The base
    // game schedules its own map prompt 100 ms after the opening pan finishes.
    private static void Watch(CanvasItem owner, IScreenContext screen, Func<bool> ready, Func<MerchantTutorial?> build)
    {
        var timer = new Godot.Timer { WaitTime = .12, Autostart = true };
        int ticks = 0;
        bool invited = false;
        timer.Timeout += () =>
        {
            MerchantTutorial? modal = null;
            try
            {
                if (!owner.IsVisibleInTree() || NGame.Instance!.Transition.InTransition ||
                    NModalContainer.Instance is not { OpenModal: null } container ||
                    !ActiveScreenContext.Instance.IsCurrent(screen) || !ready())
                {
                    ticks = 0;
                    return;
                }
                if (screen is NMapScreen && !invited && ++ticks < 3) return;
                ticks = 0;
                modal = build();
                if (modal != null)
                {
                    void Cancel()
                    {
                        if (IsInstanceValid(container)) container.ClearIfOpen(modal);
                    }
                    owner.TreeExiting += Cancel;
                    modal.TreeExiting += () => { if (IsInstanceValid(owner)) owner.TreeExiting -= Cancel; };
                    container.Add(modal, true);
                    modal._configure();
                    if (TutorialProgress.Current == TutorialStep.Welcome)
                    {
                        invited = true;
                        return;
                    }
                }
                timer.QueueFree();
            }
            catch (Exception error)
            {
                timer.QueueFree();
                if (modal != null) NModalContainer.Instance?.ClearIfOpen(modal);
                ModLog.Warn($"Could not display tutorial. {error}");
            }
        };
        owner.AddChild(timer);
    }

    private Action _configure = null!;

    private static MerchantTutorial Welcome()
    {
        var modal = Create("Welcome");
        var popup = ResourceLoader.Load<PackedScene>("res://scenes/ui/vertical_popup.tscn").Instantiate<NVerticalPopup>();
        modal.AddChild(popup);
        modal._configure = () =>
        {
            popup.SetText(I18n.Text("旅行商人来了！", "The Wandering Merchant!"),
                I18n.Text("“嘿！这回我也捡到了一张地图！”\n\n想知道在哪里能遇见[gold]旅行商人[/gold]，以及怎么在他的摊位上挑选商品吗？",
                    "“Hey! I found a map, too!”\n\nWant to learn how to find the [gold]Wandering Merchant[/gold] and pick out his wares?"));
            popup.InitYesButton(new LocString("main_menu_ui", "GENERIC_POPUP.confirm"), _ => TutorialProgress.Set(TutorialStep.Map));
            popup.InitNoButton(new LocString("main_menu_ui", "GENERIC_POPUP.cancel"), _ => TutorialProgress.Set(TutorialStep.Done));
        };
        return modal;
    }

    private static MerchantTutorial MapTip(NMapScreen map, Node2D layer, Vector2 badge, Vector2 portrait,
        NMapPoint room, Action<Node2D> drawRoute)
    {
        var modal = Create("MapTip", "map_select_ftue");
        modal._configure = () =>
        {
            var popup = modal.GetNode<Control>("Positioner/FtuePopup");
            SetTip(popup, "Description", I18n.Text("提示：寻找旅行商人！", "Tip: Find the Wandering Merchant!"),
                I18n.Text("[gold]头像[/gold]标出[blue]游商[/blue]的位置，虚线只有他能走。\n你一到亮着编号的[gold]摊位[/gold]，甭管屋里有什么，\n游商都会替你赶跑，再铺开毯子摆摊。\n[red]收摊后，他就在这儿歇脚。下一幕有缘再见！[/red]",
                    "The [gold]portrait[/gold] marks the [blue]Merchant[/blue]. Only he can follow the dashed line. Reach a lit [gold]stall[/gold] and he’ll shoo everyone out and set up shop.\n[red]He’ll rest here. You might meet again next act![/red]"),
                () => modal.Finish(TutorialStep.Shop));
            modal.Highlight(room);
            modal.PointAtStall(map, layer, badge, portrait, popup, drawRoute);
        };
        return modal;
    }

    private static MerchantTutorial ShopTip(NBlitzMerchantRoom shop)
    {
        var modal = Create("ShopTip", "merchant_ftue");
        modal._configure = () =>
        {
            var popup = modal.GetNode<Control>("FtuePopup");
            SetTip(popup, "DescriptionContainer/Description", I18n.Text("提示：这次不收金币！", "Tip: Keep your Gold!"),
                I18n.Text("和来自[blue]极速模式[/blue]的[gold]旅行商人[/gold]聊聊吧！\n\n“六件货，先给你挑 [gold]3 次[/gold]！\n不过嘛……有时候，免费的东西也得付点[red]代价[/red]。”",
                    "Talk to the [gold]Wandering Merchant[/gold] from [blue]Blitz[/blue] mode.\n\n“Six wares, [gold]3 picks[/gold] to start!\nMind you… even freebies can come at a [red]price[/red].”"),
                () => modal.Finish(TutorialStep.Done));
            var button = shop.MerchantButton;
            modal.Highlight(button);
            var hitbox = modal.GetNode<NButton>("SneakyHitbox");
            void Align()
            {
                var bounds = button.GetGlobalRect();
                hitbox.GlobalPosition = bounds.Position;
                hitbox.Size = bounds.Size;
                modal.GetNode<Control>("Arrow").GlobalPosition = bounds.Position - new Vector2(111, 245);
            }
            Align();
            modal.Resized += Align;
            hitbox.Released += _ =>
            {
                modal.Finish(TutorialStep.Done);
                shop.OpenInventory();
            };
        };
        return modal;
    }

    private static MerchantTutorial Create(string name, string? template = null)
    {
        var modal = new MerchantTutorial { Name = "WanderingMerchant" + name, AnchorRight = 1, AnchorBottom = 1, ZIndex = 2 };
        if (template == null) return modal;
        // Keep the original labels, controls and animations. Only the children
        // enter the tree, so the game's tutorial callbacks never get attached.
        var source = ResourceLoader.Load<PackedScene>($"res://scenes/ftue/{template}.tscn").Instantiate<Control>();
        foreach (var child in source.GetChildren())
        {
            source.RemoveChild(child);
            modal.AddChild(child);
        }
        source.Free();
        return modal;
    }

    private static void SetTip(Control popup, string bodyPath, string title, string body, Action confirm)
    {
        popup.GetNode<MegaLabel>("Header").SetTextAutoSize(title);
        popup.GetNode<MegaRichTextLabel>(bodyPath).SetTextAutoSize(body);
        popup.GetNode<NButton>("FtueConfirmButton").Released += _ => confirm();
    }

    private void Finish(TutorialStep step)
    {
        TutorialProgress.Set(step);
        NModalContainer.Instance?.ClearIfOpen(this);
    }

    private void Highlight(CanvasItem target)
    {
        int old = target.ZIndex;
        target.ZIndex = old + 1;
        TreeExiting += () =>
        {
            if (IsInstanceValid(target)) target.ZIndex = old;
        };
    }

    private void PointAtStall(NMapScreen map, Node2D layer, Vector2 badge, Vector2 portrait, Control popup,
        Action<Node2D> drawRoute)
    {
        // Raising the entire original route would paint its offscreen end over the top bar.
        var clip = new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(clip);
        MoveChild(clip, 0);
        clip.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        clip.OffsetTop = NRun.Instance!.GlobalUi.TopBar.LeftContainer.GetGlobalRect().End.Y;
        var route = new Node2D();
        route.Draw += () => drawRoute(route);
        clip.AddChild(route);
        Vector2 InModal(Vector2 p) => GetGlobalTransformWithCanvas().AffineInverse() * (layer.GetGlobalTransformWithCanvas() * p);
        var arrow = popup.GetNode<TextureRect>("Arrow");
        var before = ScrollTarget(map);
        // Frame the portrait and stall together when they fit. Use the map's own
        // scrolling so closing the tip can return to the player's original view.
        float y = InModal(badge).Y;
        float portraitY = InModal(portrait).Y;
        if (y < 150 || y > Size.Y - 100 || portraitY > Size.Y - 60)
        {
            float destination = Mathf.Clamp((Size.Y + 60 - (portraitY - y)) * .5f, 175, Size.Y * .48f);
            ScrollTarget(map) = new Vector2(before.X, before.Y + destination - y);
            TreeExiting += () => { if (IsInstanceValid(map)) ScrollTarget(map) = before; };
        }

        void Align()
        {
            route.Transform = clip.GetGlobalTransformWithCanvas().AffineInverse() * layer.GetGlobalTransformWithCanvas();
            var at = InModal(badge);
            bool right = at.X < Size.X / 2, below = at.Y < Size.Y / 2;
            var panel = at + new Vector2(right ? 260 : -260 - popup.Size.X, below ? 30 : -30 - popup.Size.Y);
            panel = panel.Clamp(new Vector2(28, 100), Size - popup.Size - new Vector2(28, 32));
            popup.GlobalPosition = GlobalPosition + panel;
            arrow.Rotation = 0;
            arrow.FlipH = !right;
            arrow.FlipV = below;
            arrow.GlobalPosition = GlobalPosition + at + new Vector2(right ? 125 : -125, below ? 165 : -165) - arrow.Size * .5f;
        }
        Align();
        Resized += Align;
        var scroll = map.GetNode<Control>("TheMap");
        scroll.ItemRectChanged += Align;
        TreeExiting += () => { if (IsInstanceValid(scroll)) scroll.ItemRectChanged -= Align; };
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_actAnimTween")]
    private static extern ref Tween? ActAnimation(NMapScreen map);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_isInputDisabled")]
    private static extern ref bool InputDisabled(NMapScreen map);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_targetDragPos")]
    private static extern ref Vector2 ScrollTarget(NMapScreen map);
}
