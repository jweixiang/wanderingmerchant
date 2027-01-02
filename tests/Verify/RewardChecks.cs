using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using WanderingMerchant;
using EntryType = MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantEntryType;

internal static partial class Program
{
    private static void CheckRewardReopen()
    {
        const string seed = "rewardcheck";
        foreach (int count in new[] { 1, 2 })
        for (int take = 0; take <= count; take++)
        {
            bool[] uninterrupted = [];
            WithStockSession(seed, (run, sync, _) => uninterrupted = BuyAfterRelic(run, sync, count, take, reopen: false));
            WithStockSession(seed, (run, sync, _) =>
                Check(uninterrupted.SequenceEqual(BuyAfterRelic(run, sync, count, take, reopen: true)),
                    $"Reopening changed which cards were upgraded (relics taken: {take}/{count})"));
        }
        Console.WriteLine("Rewards: single and double relics, take all/none/one, one charge, focus and reopen");
    }

    private static T WithRewardSession<T>(RunState run, Func<RewardsSetSynchronizer, T> test)
    {
        var player = run.Players.Single();
        var manager = RunManager.Instance;
        var net = manager.NetService;
        using var rewards = new RewardsSetSynchronizer(new RunLocationTargetedMessageBuffer(net), net, run, player.NetId);
        var oldRewards = manager.RewardsSetSynchronizer;
        var oldSelector = RewardsSet.testSelector;
        try
        {
            Set(manager, "<RewardsSetSynchronizer>k__BackingField", rewards);
            return test(rewards);
        }
        finally
        {
            RewardsSet.testSelector = oldSelector;
            Set(manager, "<RewardsSetSynchronizer>k__BackingField", oldRewards);
        }
    }

    private static bool[] BuyAfterRelic(RunState run, MerchantSynchronizer sync, int count, int take, bool reopen) =>
        WithRewardSession(run, rewards =>
        {
            var player = run.Players.Single();
            run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            int gold = player.Gold;
            var upgraded = BuyRelicsAndUpgrade(run, sync, rewards, count, take, reopen);
            BlitzStock.Close(player);
            Check(player.Gold == gold, "A free merchant reward changed gold");
            return upgraded;
        });

    private static bool[] BuyRelicsAndUpgrade(RunState run, MerchantSynchronizer sync,
        RewardsSetSynchronizer rewards, int count, int take, bool reopen)
    {
        const string shelf = "relic-and-upgrades";
        var player = run.Players.Single();
        RelicModel[] relics = count == 1 ? [ModelDb.Relic<IceCream>()] : [ModelDb.Relic<IceCream>(), ModelDb.Relic<Pocketwatch>()];
        int slot = count == 1 ? 0 : 5;
        var type = count == 1 ? EntryType.Relic : EntryType.TwoRelics;
        string label = $"{type} take {take}/{count}, reopen={reopen}";
        // Native startup populated both bags. Replace only this throwaway run's pools.
        Set(player, "<RelicGrabBag>k__BackingField", new RelicGrabBag());
        Set(run, "<SharedRelicGrabBag>k__BackingField", new RelicGrabBag());
        player.RelicGrabBag.Populate(relics, run.Rng.UpFront);
        run.SharedRelicGrabBag.Populate(relics, run.Rng.UpFront);
        var history = run.CurrentMapPointHistoryEntry!.GetEntry(player.NetId);
        var shops = player.PlayerRng.Shops.ToSerializable();
        var state = new StockState
        {
            Items =
            [
                new() { Type = EntryType.Relic }, new() { Type = EntryType.RandomUpgrades },
                new() { Type = EntryType.CardUpgrade }, new() { Type = EntryType.CardTransform },
                new() { Type = EntryType.CardRemoval }, new() { Type = count == 2 ? EntryType.TwoRelics : EntryType.TwoMoreChoices }
            ]
        };
        var stock = BlitzStock.Open(player, state, shelf);
        Check(CanFocusSlot(stock.BlitzEntries[slot]) &&
            relics.All(r => player.RelicGrabBag.Contains(r) && run.SharedRelicGrabBag.Contains(r)),
            $"{label}: unavailable slot or relic consumed while browsing");
        int before = player.Relics.Count;
        int curses = player.Deck.Cards.Count(c => c.Type == CardType.Curse);
        bool PoolsCleared() => relics.All(r => !player.RelicGrabBag.Contains(r) && !run.SharedRelicGrabBag.Contains(r));
        var claimed = new HashSet<ModelId>();
        RewardsSet.testSelector = async offer =>
        {
            Check(offer.Rewards.Count == count && offer.Rewards.All(r => r is RelicReward)
                && PoolsCleared() && BlitzStock.IsPurchasing(player) && !rewards.IsRewardsSetCompleted(offer),
                $"{label}: expected a pending relic offer removed from both pools");
            foreach (var reward in offer.Rewards.Cast<RelicReward>().Take(take))
            {
                // Suppress Godot audio and local discovery during Obtain.
                var local = LocalContext.NetId;
                try
                {
                    LocalContext.NetId = null;
                    Check(claimed.Add(reward.Relic!.Id) && await rewards.SelectLocalReward(reward),
                        $"{label}: failed to claim a distinct relic");
                }
                finally { LocalContext.NetId = local; }
                Check(BlitzStock.IsPurchasing(player) && state.Remaining == 3 && stock.BlitzChoicesRemaining == 3
                    && rewards.IsRewardsSetCompleted(offer) == (claimed.Count == count),
                    $"{label}: premature or incomplete reward settlement");
            }
            if (take < count) rewards.SkipLocalRewardsSet();
            Check(rewards.IsRewardsSetCompleted(offer) && offer.AllRewardsSuccessfullySelected == (take == count),
                $"{label}: nested reward set did not settle correctly");
        };
        Check(sync.PurchaseLocalEntry(stock.BlitzEntries[slot]).GetAwaiter().GetResult(), $"{label}: purchase failed");
        if (reopen) stock = ReopenStock(player, ref state, shelf);
        var used = stock.BlitzEntries[slot];
        Check(!BlitzStock.IsPurchasing(player) && ReferenceEquals(sync.GetLocalInventory(), stock)
            && !CanFocusSlot(used) && CanFocusSlot(stock.BlitzEntries[1]) &&
            !sync.PurchaseLocalEntry(used).GetAwaiter().GetResult(), $"{label}: focus or repeat purchase");
        Check(history.BlitzMerchantChoices is [{ wasPicked: true } pick] && pick.Type == type
            && state.Items[slot].Used && state.Remaining == 2 && stock.BlitzChoicesRemaining == 2
            && player.Deck.Cards.Count(c => c.Type == CardType.Curse) == curses + (count == 2 ? 1 : 0),
            $"{label}: expected exactly one purchase and its curse cost");
        Check(PoolsCleared() && player.Relics.Count == before + take && history.RelicChoices.Count == count
            && relics.All(r => player.Relics.Any(owned => owned.Id == r.Id) == claimed.Contains(r.Id)
                && history.RelicChoices.Count(c => c.choice == r.Id && c.wasPicked == claimed.Contains(r.Id)) == 1),
            $"{label}: relic ownership or reward history disagrees with selection");

        Check(sync.PurchaseLocalEntry(stock.BlitzEntries[1]).GetAwaiter().GetResult() && state.Remaining == 1,
            "Random upgrade purchase after a relic offer failed");
        // Compare deck positions to distinguish identical starter cards.
        var upgraded = player.Deck.Cards.Select(card => card.IsUpgraded).ToArray();
        Check(upgraded.Count(x => x) == 2 && shops == player.PlayerRng.Shops.ToSerializable(),
            "Expected two upgrades without advancing the ordinary shop RNG");
        return upgraded;
    }

}
