using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Blitz;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;

namespace WanderingMerchant;

internal sealed class StockState
{
    public int Remaining { get; set; } = 3;
    public List<StockItem> Items { get; set; } = [];
}

internal sealed class StockItem
{
    public BlitzMerchantEntryType Type { get; set; }
    public bool Used { get; set; }
    public string? Model { get; set; }
    public int Amount { get; set; }
}

internal static class BlitzStock
{
    // Returning to the title screen disposes the run without invoking room.Exit.
    // Do not keep the old player or the old synchronizer alive in that case.
    private static readonly ConditionalWeakTable<PlayerRngSet, Session> Sessions = new();

    internal static MerchantInventory Open(Player player, StockState state, string seed, bool loot = false)
    {
        var sync = RunManager.Instance.MerchantSynchronizer;
        if (Sessions.TryGetValue(player.PlayerRng, out var old))
        {
            if (ReferenceEquals(old.Sync, sync) && ReferenceEquals(old.Player, player))
            {
                if (ReferenceEquals(old.State, state) && old.Loot == loot && old.IsBound)
                    return old.Inventory;
                throw new InvalidOperationException("Another travelling shop is still open.");
            }
            Close(old.Player);
        }

        if (player.RunState.Players.Count != 1 || Inventories(sync).Count != 0)
            throw new InvalidOperationException("A travelling shop needs an idle single-player merchant session.");

        var inventory = Create(player, state, seed, loot);
        var session = new Session(player, state, inventory, sync, seed, loot);
        try
        {
            // Supplying the shelf skips the normal shop roll but still initializes
            // the native departure votes used by MerchantRoom.BeforeExit.
            sync.OnMerchantEntered([inventory]);
            foreach (var entry in inventory.BlitzEntries)
                entry.PurchaseCompleted += session.Purchased;
            Sessions.Add(player.PlayerRng, session);
            return inventory;
        }
        catch
        {
            session.Unbind();
            throw;
        }
    }

    internal static bool IsPurchasing(Player player) =>
        Sessions.TryGetValue(player.PlayerRng, out var s) && PurchaseInFlight(s.Inventory);

    internal static void Close(Player player)
    {
        if (!Sessions.TryGetValue(player.PlayerRng, out var s) || !ReferenceEquals(s.Player, player))
            return;
        Sessions.Remove(player.PlayerRng);
        try { s.Capture(); }
        finally { s.Unbind(); }
    }

    internal static bool IsLoot(BlitzMerchantEntry entry) =>
        Sessions.TryGetValue(entry.Player.PlayerRng, out var s) && s.Loot && s.Inventory.BlitzEntries.Contains(entry);

    internal static bool IsLoot([NotNullWhen(true)] MerchantInventory? inventory) =>
        inventory != null && Sessions.TryGetValue(inventory.Player.PlayerRng, out var s)
        && s.Loot && ReferenceEquals(s.Inventory, inventory);

    // Include disabled services that may acquire a valid target later.
    private static int Unclaimed(MerchantInventory inventory) =>
        inventory.BlitzEntries.Count(e => e.Status != BlitzMerchantEntry.BlitzEntryStatus.Used);

    private static MerchantInventory Create(Player player, StockState state, string seed, bool loot)
    {
        // Both the native factory and a few individual constructors roll Shops.
        // Keep this scope synchronous and restore the exact state even on failure.
        var shops = player.PlayerRng.Shops;
        var previous = shops.ToSerializable();
        try
        {
            shops.LoadFromSerializable(new Rng(player.PlayerRng.Seed, $"WanderingMerchant/stock/{seed}").ToSerializable());
            MerchantInventory inventory;
            if (!loot && state.Items.Count == 0)
            {
                inventory = MerchantInventory.CreateForBlitzMerchant(player);
                state.Items = inventory.BlitzEntries.Select(Describe).ToList();
            }
            else
            {
                if (state.Items.Count != 6 || state.Items.Select(i => i.Type).Distinct().Count() != 6)
                    throw new InvalidDataException("Invalid travelling merchant stock.");
                var entries = state.Items.Select(item => Restore(player, item)).ToList();
                inventory = new MerchantInventory(player, [], [], [], [], null, entries);
                inventory.Setup();
            }

            if (loot) state.Remaining = Unclaimed(inventory);
            inventory.BlitzChoicesRemaining = Math.Clamp(state.Remaining, 0, inventory.BlitzEntries.Count);
            RefreshAvailability(inventory, state);
            return inventory;
        }
        finally { shops.LoadFromSerializable(previous); }
    }

    private static StockItem Describe(BlitzMerchantEntry entry)
    {
        var item = new StockItem { Type = entry.MerchantEntryType };
        if (entry is BlitzMerchantCardEnchantEntry enchant)
        {
            var option = Enchantment(enchant);
            // A null Model records an empty roll for the whole visit. Only the
            // native tooltip gets a placeholder, never the saved shelf.
            if (option.Item1 is null)
            {
                Enchantment(enchant) = BlitzRunModel.shopEnchantmentOptions.First();
                return item;
            }
            item.Model = option.Item1.Id.ToString();
            item.Amount = option.Item2;
        }
        else if (entry is BlitzMerchantPrismaticCardRewardEntry prismatic)
            item.Model = Character(prismatic).Id.ToString();
        return item;
    }

    private static BlitzMerchantEntry Restore(Player player, StockItem item)
    {
        var entry = BlitzMerchantEntry.Generate(player, item.Type);
        if (entry is BlitzMerchantCardEnchantEntry enchant)
            Enchantment(enchant) = item.Model is { } id
                ? (ModelDb.GetById<EnchantmentModel>(ModelId.Deserialize(id)), item.Amount)
                : BlitzRunModel.shopEnchantmentOptions.First();
        else if (entry is BlitzMerchantPrismaticCardRewardEntry prismatic)
            Character(prismatic) = ModelDb.GetById<CharacterModel>(ModelId.Deserialize(item.Model!));
        if (item.Used)
            entry.SetUsed();
        return entry;
    }

    private static void RefreshAvailability(MerchantInventory inventory, StockState state)
    {
        var player = inventory.Player;
        for (int i = 0; i < inventory.BlitzEntries.Count; i++)
        {
            var entry = inventory.BlitzEntries[i];
            if (entry.Status == BlitzMerchantEntry.BlitzEntryStatus.Used) continue;

            bool available = inventory.BlitzChoicesRemaining > 0 && (entry switch
            {
                // Match CardSelectCmd and the random upgrade's own deck filter.
                BlitzMerchantCardUpgradeEntry or BlitzMerchantRandomCardUpgradesEntry =>
                    player.Deck.Cards.Any(card => card.IsUpgradable),
                BlitzMerchantCardTransformEntry =>
                    player.Deck.Cards.Any(card => card.Type != CardType.Quest && card.IsTransformable),
                BlitzMerchantGlamEntry => player.Deck.Cards.Any(ModelDb.Enchantment<Glam>().CanEnchant),
                BlitzMerchantCardRemovalEntry => Hook.ShouldAllowMerchantCardRemoval(player.RunState, player)
                    && player.Deck.Cards.Any(card => card.IsRemovable),
                BlitzMerchantCardEnchantEntry enchant => state.Items[i].Model is not null
                    && player.Deck.Cards.Any(Enchantment(enchant).Item1.CanEnchant),
                _ => entry.IsStocked
            });
            if (available == entry.IsStocked) continue;
            if (available) SetStatus(entry, BlitzMerchantEntry.BlitzEntryStatus.Available);
            else entry.SetDisabled();
            entry.OnMerchantInventoryUpdated();
        }
    }

    private sealed class Session(Player player, StockState state, MerchantInventory inventory,
        MerchantSynchronizer sync, string seed, bool loot)
    {
        internal Player Player => player;
        internal StockState State => state;
        internal MerchantInventory Inventory => inventory;
        internal MerchantSynchronizer Sync => sync;
        internal bool Loot => loot;
        internal bool IsBound => Inventories(sync) is [var current] && ReferenceEquals(current, inventory);
        private readonly int _removals = player.ExtraFields.CardShopRemovalsUsed;
        internal Rng RewardRng { get; private set; } = RewardStream(player, state, seed);

        // Key the stream by completed picks so splitting the visit or reloading
        // between two purchases cannot change the next roll.
        private static Rng RewardStream(Player player, StockState state, string seed) =>
            new(player.PlayerRng.Seed, $"WanderingMerchant/reward/{seed}/{state.Items.Count(i => i.Used)}");

        internal void Purchased(PurchaseStatus _, MerchantEntry entry)
        {
            // Closing the stall at the start of combat recorded all six offers.
            // Native selection appends the picked record, replacing the old skip.
            if (loot && entry is BlitzMerchantEntry item)
            {
                player.RunState.CurrentMapPointHistoryEntry?.GetEntry(player.NetId).BlitzMerchantChoices
                    .RemoveAll(c => !c.wasPicked && c.Type == item.MerchantEntryType);
                // Two More Choices still grants its bonus and curse. Discard
                // surplus choices once every remaining offer is covered.
                inventory.BlitzChoicesRemaining = Unclaimed(inventory);
            }
            if (entry is BlitzMerchantCardRemovalEntry && player.ExtraFields.CardShopRemovalsUsed == _removals + 1)
                player.ExtraFields.CardShopRemovalsUsed = _removals;
            Capture();
            RewardRng = RewardStream(player, state, seed);
            // UpdateEntries already deducted the choice. Notify changed slots
            // before NMerchantInventory's purchase listener recomputes navigation.
            RefreshAvailability(inventory, state);
        }

        internal void Capture()
        {
            state.Remaining = inventory.BlitzChoicesRemaining;
            for (int i = 0; i < inventory.BlitzEntries.Count; i++)
            {
                var entry = inventory.BlitzEntries[i];
                state.Items[i].Used = entry.Status == BlitzMerchantEntry.BlitzEntryStatus.Used;
            }
        }

        internal void Unbind()
        {
            foreach (var entry in inventory.BlitzEntries)
                entry.PurchaseCompleted -= Purchased;
            if (IsBound)
            {
                // Normal exits already recorded unpicked items and cleared this
                // list. A failed entry must release votes without adding history.
                Inventories(sync).Clear();
                sync.OnMerchantExited();
            }
        }
    }

    // The reward code asks for the player's shop stream during a purchase. Leave
    // the real RNG dictionary intact so even a concurrent save sees normal shops.
    [HarmonyPatch(typeof(PlayerRngSet), nameof(PlayerRngSet.Shops), MethodType.Getter)]
    private static class StockRewardRngPatch
    {
        private static void Postfix(PlayerRngSet __instance, ref Rng __result)
        {
            if (Sessions.TryGetValue(__instance, out var s)
                && PurchaseInFlight(s.Inventory) && s.IsBound)
                __result = s.RewardRng;
        }
    }

    // v0.115.0 has no public unbind, re-enable or variant setters.
    // Keep these version-sensitive accesses together.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_inventories")]
    private static extern ref List<MerchantInventory> Inventories(MerchantSynchronizer sync);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_purchaseInFlight")]
    private static extern ref bool PurchaseInFlight(MerchantInventory inventory);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Status")]
    private static extern void SetStatus(BlitzMerchantEntry entry, BlitzMerchantEntry.BlitzEntryStatus status);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_enchantment")]
    private static extern ref (EnchantmentModel, int) Enchantment(BlitzMerchantCardEnchantEntry entry);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_character")]
    private static extern ref CharacterModel Character(BlitzMerchantPrismaticCardRewardEntry entry);
}
