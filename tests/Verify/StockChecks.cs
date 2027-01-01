using System.Text.Json;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Blitz;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using WanderingMerchant;
using EntryType = MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantEntryType;

internal static partial class Program
{
    // Game logging calls Godot OS and GD.Print, neither available in the console runner.
    private static bool SkipGodotLogging() => false;

    private static void CheckStock() => WithOfflineTestMode(() =>
    {
        CheckRewardReopen();
        CheckRemovalPermission();
        WithStockSession("removal-targets", CheckRemovalTargets);
        CheckCardTargets();
        WithStockSession("enchant", CheckEnchantmentTargets);
        WithStockSession("placeholder", CheckEnchantmentPlaceholder);
        WithStockSession("stockcheck", CheckShelves);
    });

    private static void WithOfflineTestMode(Action test)
    {
        bool oldMode = TestMode.IsOn;
        var offline = new Harmony("wanderingmerchant.verify.headless");
        try
        {
            var skip = new HarmonyMethod(typeof(Program), nameof(SkipGodotLogging));
            offline.Patch(AccessTools.Method(typeof(Logger), "GetIsRunningFromGodotEditor"), prefix: skip);
            offline.Patch(AccessTools.Method(typeof(Logger).Assembly.GetType("MegaCrit.Sts2.Core.Logging.ConsoleLogPrinter"), "Print"), prefix: skip);
            TestMode.IsOn = true;
            test();
        }
        finally
        {
            TestMode.IsOn = oldMode;
            offline.UnpatchAll(offline.Id);
        }
    }

    private static void WithStockSession(string seed, Action<RunState, MerchantSynchronizer, TestCardSelector> check,
        params ModifierModel[] modifiers)
    {
        var run = CreateRun(seed, 0, modifiers);
        var player = run.Players.Single();
        var manager = RunManager.Instance;
        var oldSync = manager.MerchantSynchronizer;
        var oldSelectors = manager.CardSelectorStack;
        var oldId = LocalContext.NetId;
        try
        {
            LocalContext.NetId = player.NetId;
            var net = manager.NetService;
            using var sync = new MerchantSynchronizer(net, run, new RunLocationTargetedMessageBuffer(net),
                new MapSelectionSynchronizer(net, null!, run), null);
            Set(manager, "<MerchantSynchronizer>k__BackingField", sync);
            var selectors = new CardSelectorStack(run);
            Set(manager, "<CardSelectorStack>k__BackingField", selectors);
            var selector = new TestCardSelector();
            using var choice = selectors.UseSelector(player, selector);
            check(run, sync, selector);
        }
        finally
        {
            BlitzStock.Close(player);
            Set(manager, "<MerchantSynchronizer>k__BackingField", oldSync);
            Set(manager, "<CardSelectorStack>k__BackingField", oldSelectors);
            LocalContext.NetId = oldId;
        }
    }

    private static (string Seed, StockState State, MerchantInventory Inventory) GenerateShelfWith(
        Player player, params EntryType[] required)
    {
        for (int i = 0; i < 100; i++)
        {
            string seed = $"shelf-{i}";
            var state = new StockState();
            var inventory = BlitzStock.Open(player, state, seed);
            if (required.All(type => inventory.BlitzEntries.Any(e => e.MerchantEntryType == type)))
                return (seed, state, inventory);
            BlitzStock.Close(player);
        }
        throw new InvalidOperationException($"No generated shelf contained {string.Join(", ", required)}.");
    }

    private static MerchantInventory ReopenStock(Player player, ref StockState state, string seed)
    {
        BlitzStock.Close(player);
        state = JsonSerializer.Deserialize<StockState>(JsonSerializer.Serialize(state))!;
        return BlitzStock.Open(player, state, seed);
    }

    private static void CheckRemovalPermission()
    {
        string? baseline = null;
        foreach (bool hoarder in new[] { false, true })
        {
            ModifierModel[] modifiers = hoarder ? [ModelDb.Modifier<Hoarder>().ToMutable()] : [];
            WithStockSession("removal", (run, sync, selector) =>
            {
                var player = run.Players.Single();
                var (seed, state, inventory) = GenerateShelfWith(player, EntryType.CardRemoval);
                string items = JsonSerializer.Serialize(state.Items);
                baseline ??= items;
                Check(run.GameMode == GameMode.Standard && run.IsCustomGame == hoarder && baseline == items,
                    "Removal permission needs matching ordinary and custom standard shelves");
                int count = player.Deck.Cards.Count;
                var removal = inventory.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single();
                Check(removal.IsStocked == !hoarder, "Incorrect removal permission on a generated shelf");
                if (hoarder)
                {
                    selector.PrepareToSelect(new int[] { 0 });
                    Check(!sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult() && state.Remaining == 3
                        && player.Deck.Cards.Count == count, "Hoarder allowed removal on a generated shelf");
                }

                inventory = ReopenStock(player, ref state, seed);
                removal = inventory.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single();
                Check(removal.IsStocked == !hoarder, "Incorrect removal permission on a restored shelf");
                selector.PrepareToSelect(new int[] { 0 });
                Check(sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult() == !hoarder
                    && state.Remaining == (hoarder ? 3 : 2) && player.Deck.Cards.Count == count - (hoarder ? 0 : 1),
                    "Restored removal did not respect the run's merchant rule");
            }, modifiers);
        }
        Console.WriteLine("Removal: ordinary and Hoarder runs, generated and restored shelves");
    }

    private static void CheckRemovalTargets(RunState run, MerchantSynchronizer sync, TestCardSelector selector)
    {
        var player = run.Players.Single();
        player.Deck.Clear();
        var (seed, state, inventory) = GenerateShelfWith(player, EntryType.CardRemoval, EntryType.CardRewards);
        var removal = inventory.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single();
        Check(!removal.IsStocked && !sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult(),
            "Removal was available with an empty deck");

        var curse = run.CreateCard<AscendersBane>(player);
        player.Deck.AddInternal(curse);
        inventory = ReopenStock(player, ref state, seed);
        removal = inventory.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single();
        Check(!curse.IsRemovable && !removal.IsStocked && !sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult()
            && state.Remaining == 3, "Restored shelf allowed removal with only an unremovable curse");
        bool enabled = false;
        removal.EntryUpdated += () => enabled |= removal.IsStocked;
        var card = run.CreateCard<StrikeIronclad>(player);
        var reward = inventory.BlitzEntries.Single(e => e.MerchantEntryType == EntryType.CardRewards);
        CompleteSelection(inventory, reward, () => player.Deck.AddInternal(card));
        Check(enabled && removal.IsStocked, "Gaining a removable card did not refresh removal");
        selector.PrepareToSelect(new[] { card });
        Check(sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult() && state.Remaining == 1
            && player.Deck.Cards is [AscendersBane], "Could not remove the new card without reopening");
    }

    private static void CompleteSelection(MerchantInventory inventory, BlitzMerchantEntry entry, Action? apply = null)
    {
        Check(inventory.TryBeginPurchase(), "Could not begin selection");
        try
        {
            apply?.Invoke();
            entry.SetUsed();
            entry.InvokePurchaseCompleted(entry);
        }
        finally { inventory.EndPurchase(); }
    }

    private static void CheckCardTargets()
    {
        foreach (var (seed, target, trigger, reward) in new[]
        {
            ("6", EntryType.CardUpgrade, EntryType.RandomUpgrades, EntryType.RareCardReward),
            ("6", EntryType.RandomUpgrades, EntryType.CardUpgrade, EntryType.RareCardReward),
            ("1", EntryType.CardTransform, EntryType.CardRemoval, EntryType.CardRewards),
            ("14", EntryType.Glam, EntryType.CardRemoval, EntryType.ColorlessCardReward)
        })
        foreach (bool gainWhileOpen in new[] { false, true })
        {
            WithStockSession(seed, (run, sync, selector) =>
            {
                string label = $"Seed {seed}, {target}, gain while open={gainWhileOpen}";
                var player = run.Players.Single();
                player.Deck.Clear();
                var strike = run.CreateCard<StrikeIronclad>(player);
                player.Deck.AddInternal(strike);
                if (trigger == EntryType.CardRemoval)
                    player.Deck.AddInternal(run.CreateCard<SpoilsMap>(player));

                var state = new StockState();
                string plan = Journey.PlanSeed(run);
                var inventory = BlitzStock.Open(player, state, plan);
                BlitzMerchantEntry Slot(EntryType type) => inventory.BlitzEntries.Single(e => e.MerchantEntryType == type);
                bool Buy(EntryType type) => sync.PurchaseLocalEntry(Slot(type)).GetAwaiter().GetResult();
                Check(Slot(target).IsStocked && CanFocusSlot(Slot(target)), $"{label}: initially unavailable");
                bool disabled = false;
                Slot(target).EntryUpdated += () => disabled |= !Slot(target).IsStocked;
                if (trigger != EntryType.RandomUpgrades) selector.PrepareToSelect(new[] { strike });
                Check(Buy(trigger) && disabled, $"{label}: lost target without updating the slot");
                void CheckDisabled()
                {
                    Check(!Slot(target).IsStocked && !CanFocusSlot(Slot(target)) && !Buy(target)
                        && !state.Items.Single(i => i.Type == target).Used && state.Remaining == 2
                        && !BlitzStock.IsPurchasing(player), $"{label}: missing target still selectable or charged");
                }
                CheckDisabled();
                inventory = ReopenStock(player, ref state, plan);
                CheckDisabled();

                var gained = run.CreateCard<StrikeIronclad>(player);
                if (gainWhileOpen)
                {
                    bool enabled = false;
                    Slot(target).EntryUpdated += () => enabled |= Slot(target).IsStocked;
                    CompleteSelection(inventory, Slot(reward), () => player.Deck.AddInternal(gained));
                    Check(enabled, $"{label}: no notification for restored target");
                }
                else
                {
                    BlitzStock.Close(player);
                    player.Deck.AddInternal(gained);
                    inventory = BlitzStock.Open(player, state, plan);
                }
                if (target == EntryType.CardUpgrade) selector.PrepareToSelect(new[] { gained });
                Check(CanFocusSlot(Slot(target)) && Buy(target) && state.Remaining == (gainWhileOpen ? 0 : 1)
                    && !BlitzStock.IsPurchasing(player), $"{label}: could not buy after regaining a target");
                inventory = ReopenStock(player, ref state, plan);
                Check(Slot(target).Status == BlitzMerchantEntry.BlitzEntryStatus.Used && !Buy(target)
                    && (!gainWhileOpen || inventory.BlitzEntries.All(e => !CanFocusSlot(e))),
                    $"{label}: used or exhausted stock became selectable");
            });
        }
        Console.WriteLine("Stock: seeds 6/1/14, upgrade, random upgrades, transform, Glam, target recovery and focus");
    }

    // Exercise the native vertical navigation filter without creating a Godot scene.
    private static bool CanFocusSlot(BlitzMerchantEntry entry)
    {
        var view = (NMerchantInventory)RuntimeHelpers.GetUninitializedObject(typeof(NMerchantInventory));
        var slot = (NBlitzMerchantSlot)RuntimeHelpers.GetUninitializedObject(typeof(NBlitzMerchantSlot));
        GC.SuppressFinalize(view);
        GC.SuppressFinalize(slot);
        Set(slot, "_blitzEntry", entry);
        return ReferenceEquals(GetClosestStockedSlot(view, 0, [slot]), slot);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetClosestStockedSlot")]
    private static extern Godot.Control? GetClosestStockedSlot(NMerchantInventory view, int index, List<NMerchantSlot> row);

    private static void CheckEnchantmentTargets(RunState run, MerchantSynchronizer sync, TestCardSelector selector)
    {
        var player = run.Players.Single();
        var (nimble, amount) = BlitzRunModel.shopEnchantmentOptions.Single(o => o.Item1 is Nimble);
        const string seed = "nimble";
        // A previous purchase, a fresh shelf, or an earlier Two More Choices.
        foreach (int choices in new[] { 2, 3, 4 })
        {
            player.Deck.Clear();
            player.Deck.AddInternal(run.CreateCard<DefendIronclad>(player));
            player.Deck.AddInternal(run.CreateCard<StrikeIronclad>(player));
            var state = new StockState
            {
                Remaining = choices,
                Items =
                [
                    new() { Type = EntryType.CardEnchant, Model = nimble.Id.ToString(), Amount = amount },
                    new() { Type = EntryType.CardRemoval },
                    new() { Type = EntryType.CardRewards },
                    new() { Type = EntryType.CardUpgrade, Used = choices == 2 },
                    new() { Type = EntryType.RandomUpgrades },
                    new() { Type = EntryType.TwoMoreChoices, Used = choices == 4 }
                ]
            };
            var inventory = BlitzStock.Open(player, state, seed);
            var enchant = inventory.BlitzEntries.OfType<BlitzMerchantCardEnchantEntry>().Single();
            Check(enchant.IsStocked, "Nimble unavailable with a valid target");
            bool disabled = false;
            enchant.EntryUpdated += () => disabled |= !enchant.IsStocked;
            selector.PrepareToSelect(new int[] { 0 });
            var removal = inventory.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single();
            Check(sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult() && !player.Deck.Cards.Any(nimble.CanEnchant)
                && disabled && !enchant.IsStocked && !CanFocusSlot(enchant),
                "Removing the last target did not disable Nimble and notify the shop");

            inventory = ReopenStock(player, ref state, seed);
            enchant = inventory.BlitzEntries.OfType<BlitzMerchantCardEnchantEntry>().Single();
            Check(!enchant.IsStocked && !state.Items[0].Used, "Reopening without a target lost the pending enchantment");
            bool enabled = false;
            enchant.EntryUpdated += () => enabled |= enchant.IsStocked;
            var reward = inventory.BlitzEntries.Single(e => e.MerchantEntryType == EntryType.CardRewards);
            var card = run.CreateCard<DefendIronclad>(player);
            // Stand in for the reward screen only. Removal and enchanting use native purchases.
            CompleteSelection(inventory, reward, () => player.Deck.AddInternal(card));
            Check(state.Remaining == choices - 2 && enabled == (choices > 2) && enchant.IsStocked == (choices > 2)
                && CanFocusSlot(enchant) == (choices > 2),
                $"Wrong Nimble availability or notification after gaining a target with {state.Remaining} picks left");
            if (choices > 2)
            {
                Check(sync.PurchaseLocalEntry(enchant).GetAwaiter().GetResult()
                    && card.Enchantment is Nimble applied && applied.Amount == amount && state.Items[0].Used,
                    "Could not buy the original Nimble on the new card without reopening");
                player.Deck.AddInternal(run.CreateCard<DefendIronclad>(player));
                inventory = ReopenStock(player, ref state, seed);
                enchant = inventory.BlitzEntries.OfType<BlitzMerchantCardEnchantEntry>().Single();
                Check(enchant.Status == BlitzMerchantEntry.BlitzEntryStatus.Used && state.Remaining == choices - 3,
                    "A new target revived a used enchantment");
            }
            Check(!sync.PurchaseLocalEntry(enchant).GetAwaiter().GetResult(), "Bought an exhausted or used enchantment");
            BlitzStock.Close(player);
        }
        Console.WriteLine("Nimble: removed and regained targets, availability events, native purchase, exhaustion and reuse");
    }

    private static void CheckEnchantmentPlaceholder(RunState run, MerchantSynchronizer sync, TestCardSelector _)
    {
        var player = run.Players.Single();
        player.Deck.Clear();
        var (seed, state, inventory) = GenerateShelfWith(player, EntryType.CardEnchant, EntryType.CardRewards);
        var enchant = inventory.BlitzEntries.OfType<BlitzMerchantCardEnchantEntry>().Single();
        var slot = state.Items.Single(i => i.Type == EntryType.CardEnchant);
        var placeholder = BlitzRunModel.shopEnchantmentOptions.First().Item1;
        Check(!enchant.IsStocked && slot is { Model: null, Amount: 0, Used: false },
            "Empty enchantment roll saved its tooltip placeholder as stock");
        Check(enchant.GenerateHistoryEntry(false).modelId == placeholder.Id, "Missing safe placeholder for an empty roll");
        var card = run.CreateCard<StrikeIronclad>(player);
        var reward = inventory.BlitzEntries.Single(e => e.MerchantEntryType == EntryType.CardRewards);
        CompleteSelection(inventory, reward, () => player.Deck.AddInternal(card));
        Check(placeholder.CanEnchant(card) && !enchant.IsStocked, "A newly eligible card enabled the placeholder");
        inventory = ReopenStock(player, ref state, seed);
        enchant = inventory.BlitzEntries.OfType<BlitzMerchantCardEnchantEntry>().Single();
        Check(!enchant.IsStocked && enchant.GenerateHistoryEntry(false).modelId == placeholder.Id
            && !sync.PurchaseLocalEntry(enchant).GetAwaiter().GetResult()
            && state.Remaining == 2 && card.Enchantment == null, "Reopening sold the tooltip placeholder");
        Console.WriteLine("Enchantment: empty roll stays unavailable after a new target and reopening");
    }

    private static void CheckShelves(RunState run, MerchantSynchronizer sync, TestCardSelector selector)
    {
        var player = run.Players.Single();
        var shops = player.PlayerRng.Shops.ToSerializable();
        var seen = new HashSet<BlitzMerchantEntryType>();
        var bought = new HashSet<BlitzMerchantEntryType>();
        int gold = player.Gold;

        static string[] Items(MerchantInventory inv) => inv.BlitzEntries
            .Select(e => $"{e.MerchantEntryType}/{e.GenerateHistoryEntry(false).modelId}/{e.Status}").ToArray();

        for (int i = 0; i < 100; i++)
        {
            string seed = $"shelf-{i}";
            var state = new StockState();
            var inv = BlitzStock.Open(player, state, seed);
            Check(ReferenceEquals(sync.GetLocalInventory(), inv) && inv.BlitzChoicesRemaining == 3, "Initial stock binding");
            Check(inv.BlitzEntries.Count == 6 && inv.BlitzEntries.Take(5).All(e => !e.IsCursed)
                && inv.BlitzEntries[^1].IsCursed && inv.BlitzEntries.All(e => e.Cost == 0), "Blitz shelf composition");
            foreach (var entry in inv.BlitzEntries)
            {
                seen.Add(entry.MerchantEntryType);
                if (entry is not (BlitzMerchantCardRemovalEntry or BlitzMerchantTwoMoreChoicesEntry
                    or BlitzMerchantRandomCardUpgradesEntry) || !bought.Add(entry.MerchantEntryType)) continue;

                int cards = player.Deck.Cards.Count;
                int removals = player.ExtraFields.CardShopRemovalsUsed;
                bool extra = entry is BlitzMerchantTwoMoreChoicesEntry;
                bool remove = entry is BlitzMerchantCardRemovalEntry;
                if (remove)
                {
                    int before = state.Remaining;
                    var pending = selector.SetupForAsyncIndexSelection();
                    Task<bool> first;
                    try
                    {
                        first = sync.PurchaseLocalEntry(entry);
                        Check(BlitzStock.IsPurchasing(player) && !first.IsCompleted, "Pending removal was not locked");
                        var second = sync.PurchaseLocalEntry(entry);
                        Check(second.IsCompletedSuccessfully && !second.Result, "Overlapping purchase was not rejected immediately");
                    }
                    finally { pending.TrySetResult([]); }
                    Check(!first.GetAwaiter().GetResult() && entry.IsStocked && state.Remaining == before
                        && inv.BlitzChoicesRemaining == before && !BlitzStock.IsPurchasing(player),
                        "Cancelled removal consumed stock or left the inventory locked");
                    selector.PrepareToSelect(new int[] { 0 });
                }
                int remaining = state.Remaining + (extra ? 1 : -1);
                Check(sync.PurchaseLocalEntry(entry).GetAwaiter().GetResult(), $"Purchase {entry.MerchantEntryType}");
                Check(!sync.PurchaseLocalEntry(entry).GetAwaiter().GetResult(), "Bought the same item twice");
                Check(player.Deck.Cards.Count == cards + (extra ? 1 : remove ? -1 : 0), "Curse or card removal");
                Check(player.ExtraFields.CardShopRemovalsUsed == removals, "Changed ordinary card removal price");
                Check(!BlitzStock.IsPurchasing(player) && state.Remaining == remaining, "Unsettled purchase");
            }
            var expected = Items(inv);
            int choices = state.Remaining;
            var reopened = ReopenStock(player, ref state, seed);
            Check(expected.SequenceEqual(Items(reopened)) && reopened.BlitzChoicesRemaining == choices,
                "Reopening changed stock, variant, used status or remaining choices");
            BlitzStock.Close(player);
            Check(shops == player.PlayerRng.Shops.ToSerializable() && player.Gold == gold, "Changed standard shop RNG or gold");
        }

        Check(seen.SetEquals(Enum.GetValues<EntryType>()) && bought.Count == 3, "Incomplete stock coverage");
        var empty = BlitzStock.Open(player, new StockState { Remaining = 0 }, "exhausted");
        Check(empty.BlitzEntries.All(x => !x.IsStocked), "Exhausted stock is still available");
        BlitzStock.Close(player);
        var ordinary = new MerchantInventory(player);
        sync.SetMerchantInventory(player, ordinary);
        bool rejected = false;
        try { BlitzStock.Open(player, new StockState(), "overlap"); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && ReferenceEquals(ordinary, sync.GetLocalInventory()), "Replaced an ordinary shop");
        Console.WriteLine($"Stock: 100 shelves, {seen.Count} item types, {bought.Count} native purchases and rejections");
    }

}
