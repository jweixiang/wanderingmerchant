using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.sts2.Core.Nodes.TopBar;

namespace WanderingMerchant;

internal static class ShopView
{
    internal static MerchantRoom Create(StockState stock, string seed) => new TravellingRoom(stock, seed);

    // MerchantRoom normally chooses both the stock and the scene by GameMode.
    // Select its Blitz presentation for this room alone, keeping the standard run.
    private sealed class TravellingRoom(StockState stock, string seed) : MerchantRoom
    {
        private MerchantInventory? _inventory;

        public override async Task EnterInternal(IRunState? runState, bool isRestoringRoomStackBase)
        {
            if (isRestoringRoomStackBase || runState is not { GameMode: GameMode.Standard, Players.Count: 1 })
                throw new InvalidOperationException("The travelling merchant requires a standard single-player room.");

            var player = runState.Players[0];
            _inventory = BlitzStock.Open(player, stock, seed);
            try
            {
                if (!TestMode.IsOn)
                {
                    var background = runState.Act.GenerateBackgroundAssets(NCombatRoom.GenerateBackgroundRngForCurrentPoint(runState));
                    await PreloadManager.LoadRoomBlitzMerchantAssets(background, _inventory.BlitzEntries);
                    var shop = NBlitzMerchantRoom.Create(runState.Players, background)!;
                    NRun.Instance!.SetCurrentRoom(shop);
                    MerchantTutorial.WatchShop(shop);
                }
                await Hook.AfterRoomEntered(runState, this);
            }
            catch
            {
                _inventory = null;
                BlitzStock.Close(player);
                throw;
            }
        }

        public override async Task Exit(IRunState? runState)
        {
            if (_inventory is not { } inventory) return;
            _inventory = null;
            try { await base.Exit(runState); }
            finally { BlitzStock.Close(inventory.Player); }
        }
    }

    // The map retains its original node type for path generation and reloads.
    // The top bar uses that type for both the current room icon and its tooltip.
    [HarmonyPatch(typeof(NTopBarRoomIcon), "GetCurrentMapPointType")]
    private static class CurrentRoomIconPatch
    {
        private static void Postfix(IRunState? ____runState, ref MapPointType __result)
        {
            if (____runState?.CurrentRoom is TravellingRoom)
                __result = MapPointType.Shop;
        }
    }

    // This relic opens the shelf automatically before looking for ordinary
    // goods. It cannot buy Blitz entries and would bypass the merchant button.
    [HarmonyPatch(typeof(LordsParasol), nameof(LordsParasol.AfterRoomEntered))]
    private static class AutoPurchasePatch
    {
        private static bool Prefix(AbstractRoom room, ref Task __result)
        {
            if (room is not TravellingRoom) return true;
            __result = Task.CompletedTask;
            return false;
        }
    }

    // Both the native Proceed button and inventory.Open consult this key.
    // Visiting a Blitz stall should neither force nor complete the shop tutorial.
    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SeenFtue))]
    private static class MerchantTutorialPatch
    {
        private static bool Prefix(string ftueKey, ref bool __result)
        {
            if (ftueKey != "merchant_ftue" || RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not TravellingRoom)
                return true;
            __result = true;
            return false;
        }
    }

    // UpdateVisual restores controller focus when a new card becomes eligible,
    // but leaves the mouse hitbox disabled and the slot dimmed.
    [HarmonyPatch(typeof(NBlitzMerchantSlot), "UpdateVisual")]
    private static class RestoredTargetPatch
    {
        private static void Postfix(NBlitzMerchantSlot __instance)
        {
            if (!AlreadyDisabled(__instance)
                || __instance.Entry is not { IsStocked: true, Player.RunState.CurrentRoom: TravellingRoom })
                return;
            AlreadyDisabled(__instance) = false;
            __instance.Hitbox.MouseFilter = Control.MouseFilterEnum.Stop;
            __instance.Modulate = Colors.White;
        }

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_alreadyDisabled")]
        private static extern ref bool AlreadyDisabled(NBlitzMerchantSlot slot);
    }
}
