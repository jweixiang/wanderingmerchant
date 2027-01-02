using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace WanderingMerchant;

internal static class MerchantChallenge
{
    internal static ShopView.TravellingRoom? Target(AbstractRoom? room, bool inCombat) =>
        inCombat ? null : room as ShopView.TravellingRoom;

    // Keep the native target selector, including its closed-shelf check. Lock
    // further throws during the reaction, before the room transition starts.
    [HarmonyPatch(typeof(FoulPotion), nameof(FoulPotion.PassesCustomUsabilityCheck), MethodType.Getter)]
    private static class ThrowAllowedPatch
    {
        private static void Postfix(FoulPotion __instance, ref bool __result)
        {
            if (__result && !CombatManager.Instance.IsInProgress &&
                __instance.Owner.RunState.CurrentRoom is ShopView.TravellingRoom room)
                __result = room.CanChallenge;
        }
    }

    // OnUseWrapper handles consumption, hooks and history. Replacing OnUse
    // also skips the ordinary shop's GainGold, which runs after its dialogue.
    [HarmonyPatch(typeof(FoulPotion), "OnUse")]
    private static class ThrowPatch
    {
        private static bool Prefix(FoulPotion __instance, ref Task __result)
        {
            var run = __instance.Owner.RunState;
            var room = Target(run.CurrentRoom, CombatManager.Instance.IsInProgress);
            if (room == null) return true;
            __result = room.BeginChallenge() ? Start(room, run) : Task.CompletedTask;
            return false;
        }
    }

    private static async Task Start(ShopView.TravellingRoom room, IRunState run)
    {
        var combat = CreateCombat(run);
        if (NMerchantRoom.Instance is NBlitzMerchantRoom shop)
        {
            if (shop.Inventory.IsOpen) shop.Inventory.Close();
            NMapScreen.Instance?.SetTravelEnabled(false);
            // Returning from an overlay re-enables both buttons in NMerchantRoom.
            void LockShop()
            {
                if (!GodotObject.IsInstanceValid(shop) || !shop.IsInsideTree()) return;
                shop.ProceedButton.Disable();
                shop.MerchantButton.Disable();
            }
            LockShop();
            var screens = ActiveScreenContext.Instance;
            screens.Updated += LockShop;
            try { await React(shop.MerchantButton); }
            catch (Exception error) { ModLog.Warn($"Skipping merchant reaction. {error}"); }
            finally { screens.Updated -= LockShop; }
        }

        var manager = RunManager.Instance;
        if (manager.DebugOnlyGetState() != run || run.CurrentRoom != room) return;
        await room.BeforeExit(run);
        await room.Exit(run);
        ModLog.Info($"Starting merchant challenge at {run.CurrentMapCoord}.");
        await manager.EnterRoomWithoutExitingCurrentRoom(combat, fadeToBlack: true);
    }

    private static async Task React(NMerchantButton button)
    {
        // The Blitz button encloses the whole sprite. The standard potion
        // effect uses its top-left corner, above and to the left of the stall.
        var scene = PreloadManager.Cache.GetScene(SceneHelper.GetScenePath("vfx/vfx_slime_impact"));
        var splash = scene.Instantiate<Node2D>();
        button.GetParent().AddChildSafely(splash);
        splash.GlobalPosition = button.GlobalPosition + button.Size * new Vector2(.45f, .3f);
        var line = Rng.Chaotic.NextItem(FakeMerchant.Dialogue.FoulPotionLines);
        var bubble = button.PlayDialogue(line, 2);
        if (bubble == null) return;
        bubble.GlobalPosition += Vector2.Right * button.Size.X * .85f;
        await Cmd.Wait((float)bubble.SecondsToDisplay - 1f);
    }

    // The shop stops accepting purchases before handing off its stock. Its
    // exit captures the final used flags before the combat room is entered.
    internal static CombatRoom CreateCombat(IRunState run)
    {
        var encounter = (WanderingMerchantEncounter)ModelDb.Encounter<WanderingMerchantEncounter>().ToMutable();
        encounter.Shelf = (run.CurrentRoom as ShopView.TravellingRoom)?.Shelf;
        return new CombatRoom(encounter, run) { ShouldResumeParentEventAfterCombat = false };
    }
}
