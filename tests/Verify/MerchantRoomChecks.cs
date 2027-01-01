using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.sts2.Core.Nodes.TopBar;
using WanderingMerchant;

internal static partial class Program
{
    private static void CheckMerchantRoom() => WithOfflineTestMode(() =>
    {
        // Seed 1 offers card removal, so both kinds of merchant can sell the same service.
        foreach (bool buy in new[] { false, true })
        WithStockSession("1", (run, sync, selector) =>
        {
            RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
            run.AddVisitedMapCoord(Journey.GetDisplay()!.Stops[0]);
            var player = run.Players.Single();
            int cards = player.Deck.Cards.Count;
            int gold = player.Gold;
            int removals = player.ExtraFields.CardShopRemovalsUsed;
            var shops = player.PlayerRng.Shops.ToSerializable();

            var parasol = (LordsParasol)ModelDb.Relic<LordsParasol>().ToMutable();
            player.AddRelicInternal(parasol, silent: true);
            var lastPurchase = parasol.LastPurchaseEverythingTask;
            player.AddRelicInternal(ModelDb.Relic<MealTicket>().ToMutable(), silent: true);
            int hp = player.Creature.CurrentHp - 20;
            player.Creature.SetCurrentHpInternal(hp);
            var saves = SaveManager.Instance;
            Check(!saves.SeenFtue("merchant_ftue"), "Expected an unseen merchant tutorial in the mock profile");

            // Exercise the native icon and tooltip lookup without instantiating a Godot scene.
            var icon = (NTopBarRoomIcon)RuntimeHelpers.GetUninitializedObject(typeof(NTopBarRoomIcon));
            GC.SuppressFinalize(icon);
            Set(icon, "_runState", run);
            var original = run.CurrentMapPoint!.PointType;
            var (room, inventory) = EnterMerchant(run, sync);
            Check(TopBarPoint(icon) == MapPointType.Shop && TopBarTip(icon) == "ROOM_MERCHANT"
                && run.CurrentMapPoint.PointType == original, "The room icon disagrees with the travelling shop or changed the map");
            var history = run.CurrentMapPointHistoryEntry!.GetEntry(player.NetId);
            var entries = inventory.BlitzEntries;
            Check(saves.SeenFtue("merchant_ftue") && !saves.Progress.FtueCompleted.Contains("merchant_ftue"),
                "The travelling room should bypass the merchant tutorial without marking it complete");
            Check(parasol.LastPurchaseEverythingTask == lastPurchase && player.Creature.CurrentHp > hp,
                "Merchant hooks should heal with Meal Ticket without triggering Lord's Parasol");
            player.RemoveRelicInternal(parasol, silent: true);
            Check(run.GameMode == GameMode.Standard && inventory.IsBlitzShop && inventory.BlitzChoicesRemaining == 3
                && entries.Count == 6 && entries.Take(5).All(e => !e.IsCursed) && entries[^1].IsCursed
                && entries.All(e => e.Cost == 0) && history.BlitzMerchantChoices.Count == 0,
                "Expected a fresh 5+1 Blitz inventory in a standard run");
            if (buy)
            {
                var removal = entries.OfType<BlitzMerchantCardRemovalEntry>().Single();
                selector.PrepareToSelect(new int[] { 0 });
                Check(sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult()
                    && inventory.BlitzChoicesRemaining == 2 && !removal.IsStocked
                    && history.BlitzMerchantChoices is [{ wasPicked: true, Type: BlitzMerchantEntryType.CardRemoval }],
                    "The travelling shop did not settle a native card removal");
            }

            int picks = buy ? 1 : 0;
            Check(Journey.GetDisplay()?.Remaining == 3 - picks, "The travel map lost the remaining choices");
            LeaveMerchant(run, sync, room);
            Check(TopBarPoint(icon) == original, "The travelling shop icon persisted after departure");
            Check(player.Deck.Cards.Count == cards - picks && player.Gold == gold
                && player.ExtraFields.CardShopRemovalsUsed == removals && player.PlayerRng.Shops.ToSerializable() == shops,
                "Leaving the travelling shop changed the purchase result or ordinary merchant state");
            Check(history.BlitzMerchantChoices.Count == 6 && history.BlitzMerchantChoices.Count(c => c.wasPicked) == picks
                && entries.All(e => history.BlitzMerchantChoices.Count(c => c.Type == e.MerchantEntryType) == 1),
                "The travelling shop failed to record each picked and abandoned item exactly once");

            // A stale inventory lock must no longer be visible through the player's session.
            Check(inventory.TryBeginPurchase(), "The retired shop was left with a pending purchase");
            try { Check(!BlitzStock.IsPurchasing(player), "The retired inventory still owns the player's session"); }
            finally { inventory.EndPurchase(); }

            run.AddVisitedMapCoord(run.Map!.GetAllMapPoints().First(p => p.PointType == MapPointType.Shop).coord);
            var (ordinary, normal) = EnterMerchant(run, sync);
            var next = run.CurrentMapPointHistoryEntry!.GetEntry(player.NetId);
            Check(!saves.SeenFtue("merchant_ftue"), "The travelling room changed the ordinary shop tutorial");
            Check(!normal.IsBlitzShop && normal.BlitzEntries.Count == 0 && normal.CardEntries.Any()
                && normal.CardRemovalEntry is { IsStocked: true, Cost: > 0 },
                "An ordinary shop did not bind fresh, paid inventory after the travelling shop");
            int price = normal.CardRemovalEntry!.Cost;
            selector.PrepareToSelect(new int[] { 0 });
            Check(sync.PurchaseLocalEntry(normal.CardRemovalEntry).GetAwaiter().GetResult()
                && player.Gold == gold - price && player.Deck.Cards.Count == cards - picks - 1
                && player.ExtraFields.CardShopRemovalsUsed == removals + 1,
                "The next ordinary shop failed to charge for card removal");
            LeaveMerchant(run, sync, ordinary);
            Check(next.BlitzMerchantChoices.Count == 0 && next.CardChoices.Count > 0 && history.BlitzMerchantChoices.Count == 6,
                "Ordinary and travelling merchant histories leaked into each other");

            // Exercise a late reroll even though vanilla offers the compass at
            // the start of the act. The original coordinates may all disappear.
            run.ClearVisitedMapCoordsDebug();
            run.Map = new GoldenPathActMap(run);
            Check(Journey.GetDisplay() == null, "Changing maps granted a second merchant after departure");
        });
        Console.WriteLine("Merchant rooms: skip or take a free removal, native hooks and exits, then a paid removal");
    });

    private static (MerchantRoom, MerchantInventory) EnterMerchant(RunState run, MerchantSynchronizer sync)
    {
        var point = run.CurrentMapPoint!;
        var type = Journey.ResolveEntry(point.PointType, null);
        var banned = RunManager.BuildRoomTypeBlacklist(run.CurrentMapPointHistoryEntry, point.Children);
        var roomType = RollRoomTypeFor(RunManager.Instance, type, banned);
        Check(type == MapPointType.Shop && roomType == RoomType.Shop, "The map point did not resolve to a shop");
        var room = (MerchantRoom)CreateRoom(RunManager.Instance, roomType, type, null);
        run.AppendToMapPointHistory(type, roomType, room.ModelId);
        run.PushRoom(room);
        room.Enter(run, false).GetAwaiter().GetResult();
        Check(room.RoomType == RoomType.Shop && LeavingPlayers(sync).Count == 1,
            "Merchant entry did not register the local player for departure");
        return (room, sync.GetLocalInventory());
    }

    private static void LeaveMerchant(RunState run, MerchantSynchronizer sync, MerchantRoom room)
    {
        // TestMode bypasses departure and history in v0.115.0. Both exit callbacks
        // are safe without a scene, using the in-memory single-player service.
        bool oldMode = TestMode.IsOn;
        try
        {
            TestMode.IsOn = false;
            room.BeforeExit(run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(run.PopCurrentRoom() == room, "The wrong room was popped on merchant departure");
            room.Exit(run).GetAwaiter().GetResult();
        }
        finally { TestMode.IsOn = oldMode; }
        Check(LeavingPlayers(sync).Count == 0 && BoundInventories(sync).Count == 0,
            "The shop retained stock or departure votes");
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetCurrentMapPointType")]
    private static extern MapPointType TopBarPoint(NTopBarRoomIcon icon);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetHoverTipPrefixForRoomType")]
    private static extern string TopBarTip(NTopBarRoomIcon icon);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_playersLeaving")]
    private static extern ref List<TaskCompletionSource> LeavingPlayers(MerchantSynchronizer sync);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_inventories")]
    private static extern ref List<MerchantInventory> BoundInventories(MerchantSynchronizer sync);
}
