using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace WanderingMerchant;

[HarmonyPatch]
internal static class MerchantLoot
{
    // The game marks the room immediately before saving a win, and again
    // when restoring that save, before the room is pushed onto the stack.
    [HarmonyPostfix, HarmonyPatch(typeof(CombatRoom), nameof(CombatRoom.MarkPreFinished))]
    private static void RecordVictory(CombatRoom __instance)
    {
        if (__instance.Encounter is not WanderingMerchantEncounter ||
            __instance.CombatState.RunState is not RunState run || !Journey.Supports(run)) return;

        Journey.MarkDefeated(run);
        if (run.CurrentRoom == __instance && !TestMode.IsOn && NMapScreen.Instance is { IsOpen: true } map)
            MapOverlay.Refresh(map);
    }

    // Both a live victory and a restored victory save reach this point. Keep
    // the completed combat on the stack, so no shop entry hooks or new rolls
    // fire and the Foul Potion cannot start another fight.
    [HarmonyPrefix, HarmonyPatch(typeof(CombatRoom), nameof(CombatRoom.OfferRoomEndRewards))]
    private static bool Offer(CombatRoom __instance, ref Task __result)
    {
        if (__instance is not { IsPreFinished: true, Encounter: WanderingMerchantEncounter { Shelf: not null } })
            return true;
        var run = __instance.CombatState.RunState;
        if (!Journey.Supports(run) || run.CurrentRoom != __instance) return true;
        __result = OfferVictory(__instance);
        return false;
    }

    private static async Task OfferVictory(CombatRoom room)
    {
        var run = room.CombatState.RunState;
        var player = run.Players[0];
        if (room.ExtraRewards.TryGetValue(player, out var extras) && extras.Count > 0)
        {
            // Only offer earned extras. A custom set closes back to the battlefield
            // without rolling normal drops or sending Proceed straight to the map.
            var rewards = await RewardsCmd.GenerateCustom(player, extras);
            await Hook.BeforeCombatRewardOffered(rewards, run, room);
            // The load path must finish before the player can interact with the
            // overlay. Match CombatRoom and let the screen own the pending choice.
            _ = TaskHelper.RunSafely(rewards.Offer());
        }
        if (!TestMode.IsOn) ShowProceed(room);
    }

    // Combat unlocks map travel before the death animation finishes. Allow
    // viewing the map, but wait for the table scene to enable travel.
    [HarmonyPrefix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetTravelEnabled))]
    private static void WaitForTable(ref bool enabled)
    {
        if (enabled && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is
            CombatRoom { IsPreFinished: true, Encounter: WanderingMerchantEncounter { Shelf: not null } } &&
            NCombatRoom.Instance != null)
            enabled = false;
    }

    private static void ShowProceed(CombatRoom room)
    {
        var view = NCombatRoom.Instance!;
        var button = view.ProceedButton;
        if (view.Mode == CombatRoomMode.FinishedCombat) button.Initialize(room.CombatState.RunState);
        var screens = ActiveScreenContext.Instance;
        bool opening = false;
        void Refresh() => button.SetEnabled(!opening && screens.IsCurrent(view));
        async Task Proceed()
        {
            if (opening || !screens.IsCurrent(view)) return;
            opening = true;
            button.Disable();
            try { await ReturnToStall(room); }
            finally
            {
                if (GodotObject.IsInstanceValid(view) && view.IsInsideTree())
                {
                    opening = false;
                    Refresh();
                }
            }
        }

        button.Released += _ => TaskHelper.RunSafely(Proceed());
        screens.Updated += Refresh;
        view.TreeExiting += () => screens.Updated -= Refresh;
        button.Show();
        Refresh();
    }

    internal static async Task ReturnToStall(CombatRoom room)
    {
        var run = room.CombatState.RunState;
        if (run.CurrentRoom != room || room is not
            { IsPreFinished: true, Encounter: WanderingMerchantEncounter { Shelf: { } shelf } }) return;
        var player = run.Players[0];
        var inventory = BlitzStock.Open(player, shelf.Stock, shelf.Seed, loot: true);
        if (TestMode.IsOn) return;
        try
        {
            // Keep the native room's initial state: Proceed and the table are
            // both available, and only clicking the table opens the inventory.
            var shop = await ShopView.ShowShelf(run, inventory);
            HideMerchant(shop);
        }
        catch
        {
            BlitzStock.Close(player);
            throw;
        }
    }

    private static void HideMerchant(NBlitzMerchantRoom shop)
    {
        shop.Inventory.GetNode<CanvasItem>("%Dialogue").Hide();
        shop.Inventory.MerchantHand.GetParent<Node2D>().Hide();
        FitTableButton(shop.MerchantButton);
        var body = shop.MerchantButton.GetNode<Node2D>("%MerchantVisual");
        var sprite = new MegaSprite(body);
        var hidden = new List<GodotObject>();
        sprite.ConnectWorldTransformsChanged(Callable.From<GodotObject>(_ =>
        {
            if (hidden.Count == 0 && sprite.GetSkeleton() is { } skeleton)
                foreach (var slot in skeleton.BoundObject.Call("get_draw_order").AsGodotArray())
                {
                    var part = slot.AsGodotObject();
                    string name = part.Call("get_data").AsGodotObject().Call("get_name").AsString();
                    if (!MerchantVisuals.IsStall(name)) hidden.Add(part);
                }
            foreach (var part in hidden) part.Call("set_color", Colors.Transparent);
        }));
    }

    // The original hitbox covers the standing merchant and misses most of the
    // goods. Fit it to the rug, keeping its artwork and tokens fixed in place.
    private static void FitTableButton(NMerchantButton button)
    {
        var art = button.GetChildren().OfType<CanvasItem>()
            .Select(node => (node, node.GetGlobalTransform().Origin)).ToArray();
        // Token anchors stay in the scene even after the goods have been taken.
        // These offsets follow the v0.115.0 rug in the button's local coordinates.
        var anchor = button.GetNode<Sprite2D>("%Token2").GlobalPosition;
        var offset = button.GetGlobalTransform().AffineInverse() * anchor - new Vector2(190, 64);
        button.Position += offset;
        button.Size = new Vector2(468, 180);
        foreach (var (node, origin) in art)
        {
            if (node is Node2D sprite) sprite.GlobalPosition = origin;
            else if (node is Control control) control.GlobalPosition = origin;
        }
    }

    // The map open/close signals normally switch shop music. The music
    // controller rejects that transition while the room is a finished combat.
    [HarmonyPrefix, HarmonyPatch(typeof(NMerchantRoom), "ToggleMerchantTrack")]
    private static bool ToggleMusic(NMerchantRoom __instance) =>
        !BlitzStock.IsLoot(__instance.Inventory?.Inventory);

    [HarmonyPostfix, HarmonyPatch(typeof(NMerchantInventory), "UpdateBlitzSelectionText")]
    private static void ShowTerms(NMerchantInventory __instance, MegaRichTextLabel ____blitzSelectionText)
    {
        var inventory = __instance.Inventory;
        if (!BlitzStock.IsLoot(inventory)) return;
        ____blitzSelectionText.SetTextAutoSize(inventory.BlitzChoicesRemaining switch
        {
            0 => I18n.Text("战利品已全部领取。", "All spoils claimed."),
            _ when !inventory.BlitzEntries.Any(e => e.IsStocked) =>
                I18n.Text("剩余服务暂无可选的牌。", "No eligible cards for the remaining services."),
            _ => I18n.Text("剩余商品均可领取，每件限领一次。", "Take any remaining offers, once each.")
        });
    }

    // The native proceed button opens the map. Release the shelf only once
    // travel is committed, without recording the abandoned offers a second time.
    [HarmonyPrefix, HarmonyPatch(typeof(CombatRoom), nameof(CombatRoom.Exit))]
    internal static void Close(CombatRoom __instance)
    {
        if (__instance.Encounter is WanderingMerchantEncounter { Shelf: not null } && __instance.IsPreFinished)
            BlitzStock.Close(__instance.CombatState.RunState.Players[0]);
    }
}
