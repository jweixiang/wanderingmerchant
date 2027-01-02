using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Helpers;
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
    // Use the Blitz presentation for this room without changing the run's mode.
    internal sealed class TravellingRoom(StockState stock, string seed) : MerchantRoom
    {
        internal MerchantShelf Shelf { get; } = new(seed, stock);
        private MerchantInventory? _inventory;
        private bool _challengeStarted;
        internal bool CanChallenge => !_challengeStarted && _inventory != null && !BlitzStock.IsPurchasing(_inventory.Player);

        internal bool BeginChallenge()
        {
            if (!CanChallenge) return false;
            _challengeStarted = true;
            return true;
        }

        public override async Task EnterInternal(IRunState? runState, bool isRestoringRoomStackBase)
        {
            if (isRestoringRoomStackBase || !Journey.Supports(runState))
                throw new InvalidOperationException("The travelling merchant requires a single-player Standard or Dread run.");

            var player = runState.Players[0];
            _inventory = BlitzStock.Open(player, Shelf.Stock, Shelf.Seed);
            try
            {
                if (!TestMode.IsOn)
                {
                    var shop = await ShowShelf(runState, _inventory);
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

        // A fight keeps this room on the stack, but closes the merchant session
        // before combat so the victory save already contains the shop history.
        public override Task BeforeExit(IRunState? runState) =>
            _inventory == null ? Task.CompletedTask : base.BeforeExit(runState);

        public override async Task Exit(IRunState? runState)
        {
            if (_inventory is not { } inventory) return;
            _inventory = null;
            try { await base.Exit(runState); }
            finally { BlitzStock.Close(inventory.Player); }
        }
    }

    internal static async Task<NBlitzMerchantRoom> ShowShelf(IRunState run, MerchantInventory inventory)
    {
        var room = run.CurrentRoom;
        var background = run.Act.GenerateBackgroundAssets(NCombatRoom.GenerateBackgroundRngForCurrentPoint(run));
        await PreloadManager.LoadRoomBlitzMerchantAssets(background, inventory.BlitzEntries);
        if (RunManager.Instance.DebugOnlyGetState() != run || run.CurrentRoom != room)
            throw new OperationCanceledException("Left the room while loading the merchant's table.");
        var shop = NBlitzMerchantRoom.Create(run.Players, background)!;
        var view = NRun.Instance!;
        view.SetCurrentRoom(shop);
        // Returning to the table swaps scenes without firing RoomEntered.
        if (room is CombatRoom) view.GlobalUi.TopBar.RoomIcon.Initialize(run);
        return shop;
    }

    [HarmonyPatch(typeof(NTopBarRoomIcon))]
    private static class CurrentRoomIconPatch
    {
        // The finished combat remains current on both the battlefield and
        // the loot table. Only the latter should show the shop tooltip.
        private static MapPointType? DisplayPoint(IRunState? run) => run?.CurrentRoom switch
        {
            TravellingRoom => MapPointType.Shop,
            CombatRoom { Encounter: WanderingMerchantEncounter } fight =>
                fight.IsPreFinished && NMerchantRoom.Instance is NBlitzMerchantRoom
                    ? MapPointType.Shop : MapPointType.Monster,
            _ => null
        };

        [HarmonyPostfix, HarmonyPatch("GetCurrentMapPointType")]
        private static void Point(IRunState? ____runState, ref MapPointType __result) =>
            __result = DisplayPoint(____runState) ?? __result;

        // Native textures also depend on BaseRoom: the parent shop during
        // a live fight, but only the combat after loading a victory save.
        [HarmonyPostfix, HarmonyPatch("UpdateIcon")]
        private static void Textures(IRunState ____runState, TextureRect ____roomIcon, TextureRect ____roomIconOutline)
        {
            if (DisplayPoint(____runState) is not { } point) return;
            var type = point == MapPointType.Shop ? RoomType.Shop : RoomType.Monster;
            if (____runState.BaseRoom?.RoomType == type) return;
            var cache = PreloadManager.Cache;
            ____roomIcon.Texture = cache.GetCompressedTexture2D(ImageHelper.GetRoomIconPath(point, type, null)!);
            ____roomIconOutline.Texture = cache.GetCompressedTexture2D(ImageHelper.GetRoomIconOutlinePath(point, type, null)!);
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
            if (ftueKey != "merchant_ftue" || RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not
                (TravellingRoom or CombatRoom { IsPreFinished: true, Encounter: WanderingMerchantEncounter { Shelf: not null } }))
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
            if (!AlreadyDisabled(__instance) || __instance.Entry is not BlitzMerchantEntry { IsStocked: true } entry
                || (entry.Player.RunState.CurrentRoom is not TravellingRoom && !BlitzStock.IsLoot(entry)))
                return;
            AlreadyDisabled(__instance) = false;
            __instance.Hitbox.MouseFilter = Control.MouseFilterEnum.Stop;
            __instance.Modulate = Colors.White;
        }

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_alreadyDisabled")]
        private static extern ref bool AlreadyDisabled(NBlitzMerchantSlot slot);
    }
}
