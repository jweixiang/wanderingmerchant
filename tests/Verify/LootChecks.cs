using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using WanderingMerchant;
using EntryType = MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantEntryType;

internal static partial class Program
{
    private static void CheckLoot()
    {
        CheckEarnedRewards();
        foreach (var special in new[] { EntryType.Glam, EntryType.TwoMoreChoices })
        WithStockSession("loot", (run, sync, selector) =>
        {
            var player = run.Players.Single();
            int cards = player.Deck.Cards.Count;
            int curses = player.Deck.Cards.Count(c => c.Type == CardType.Curse);
            int gold = player.Gold;
            int removals = player.ExtraFields.CardShopRemovalsUsed;
            var shops = player.PlayerRng.Shops.ToSerializable();
            var state = new StockState
            {
                Remaining = 0,
                Items =
                [
                    new() { Type = EntryType.CardRemoval },
                    new() { Type = EntryType.RandomUpgrades },
                    new() { Type = EntryType.CardUpgrade, Used = true },
                    new() { Type = EntryType.CardRewards, Used = true },
                    new() { Type = EntryType.Relic, Used = true },
                    new() { Type = special }
                ]
            };
            run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            var history = run.CurrentMapPointHistoryEntry!.GetEntry(player.NetId).BlitzMerchantChoices;
            foreach (var item in state.Items) history.Add(new(item.Type, item.Used));

            var inventory = BlitzStock.Open(player, state, "loot", loot: true);
            var entries = inventory.BlitzEntries;
            bool Claim(int slot) => sync.PurchaseLocalEntry(entries[slot]).GetAwaiter().GetResult();
            Check(entries.Select(e => e.MerchantEntryType).SequenceEqual(state.Items.Select(i => i.Type))
                && entries.Skip(2).Take(3).All(e => e.Status == BlitzMerchantEntry.BlitzEntryStatus.Used)
                && entries[5].IsCursed && CanFocusSlot(entries[5])
                && inventory.BlitzChoicesRemaining == 3 && state.Remaining == 3
                && !Claim(2) && CanFocusSlot(entries[0]) && CanFocusSlot(entries[1]),
                "Victory failed to unlock the exhausted shelf or revived a pre-combat purchase");

            selector.PrepareToSelect(Array.Empty<int>());
            Check(!Claim(0) && !BlitzStock.IsPurchasing(player) && entries[0].IsStocked
                && inventory.BlitzChoicesRemaining == 3 && state.Remaining == 3
                && !state.Items[0].Used && history.Count == 6 && history.Count(c => c.wasPicked) == 3,
                "Cancelled loot removal spent a choice, changed history or locked the shelf");
            if (special == EntryType.Glam)
                selector.PrepareToSelect(new int[] { 0 });
            Check(Claim(5) && !Claim(5) && state.Items[5].Used
                && (special != EntryType.Glam || player.Deck.Cards.Any(c => c.Enchantment is Glam))
                && player.Deck.Cards.Count(c => c.Type == CardType.Curse) == curses + 1
                && inventory.BlitzChoicesRemaining == 2 && state.Remaining == 2,
                $"{special} loot failed to apply its curse once or left an incorrect choice count");

            selector.PrepareToSelect(new int[] { 0 });
            Check(Claim(0) && !Claim(0) && Claim(1) && player.Deck.Cards.Count == cards
                && inventory.BlitzChoicesRemaining == 0 && state.Remaining == 0
                && player.Deck.Cards.Count(c => c.IsUpgraded) == 2 && entries.All(e => !e.IsStocked),
                "Could not claim all remaining services exactly once after cancelling");
            BlitzStock.Close(player);
            Check(history.Count == 6 && state.Items.All(i => i.Used
                    && history.Count(c => c.Type == i.Type && c.wasPicked) == 1),
                "Loot duplicated an offer or failed to replace a skipped offer in history");
            var reopened = BlitzStock.Open(player, state, "loot", loot: true);
            Check(reopened.BlitzChoicesRemaining == 0 && reopened.BlitzEntries.All(e => !e.IsStocked)
                && !sync.PurchaseLocalEntry(reopened.BlitzEntries[0]).GetAwaiter().GetResult()
                && !sync.PurchaseLocalEntry(reopened.BlitzEntries[5]).GetAwaiter().GetResult(),
                "Reopening an empty loot shelf granted a second claim");
            BlitzStock.Close(player);
            Check(player.Gold == gold && player.ExtraFields.CardShopRemovalsUsed == removals
                && player.PlayerRng.Shops.ToSerializable() == shops, "Loot changed ordinary shop costs or RNG");
        });
        Console.WriteLine("Loot: exhausted shelf, cancellation, cursed Glam and Two More Choices, repeat claims and history");
    }

    private static void CheckEarnedRewards()
    {
        foreach (bool reload in new[] { false, true })
        WithStockSession("1", (run, sync, _) =>
        {
            var player = run.Players.Single();
            RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
            run.AddVisitedMapCoord(Journey.GetDisplay()!.Stops[0]);
            var (shop, _) = EnterMerchant(run, sync);
            var room = MerchantChallenge.CreateCombat(run);
            LeaveMerchant(run, sync, shop);
            room.AddExtraReward(player, new GoldReward(30, player, false));
            room.AddExtraReward(player, new CardRemovalReward(player));
            room.MarkPreFinished();
            if (reload) room = CombatRoom.FromSerializable(RoundTrip(room.ToSerializable()), run);
            run.PushRoom(room);
            var sets = WithRewardSession(run, rewards =>
            {
                var shown = new List<RewardsSet>();
                RewardsSet.testSelector = set =>
                {
                    shown.Add(set);
                    rewards.SkipLocalRewardsSet();
                    return Task.CompletedTask;
                };
                room.OfferRoomEndRewards().GetAwaiter().GetResult();
                return shown;
            });
            Check(sets is [{ Room: null, Rewards: var items }] && items.Count == 2 &&
                items.OfType<GoldReward>().Single().Amount == 30 && items.OfType<CardRemovalReward>().Count() == 1 &&
                BoundInventories(sync).Count == 0 && run.CurrentRoom == room,
                $"Expected just the earned rewards before returning to the stall (reload={reload})");
        });
        Console.WriteLine("Victory rewards: earned gold and removal only, live and restored, skip before Proceed");
    }
}
