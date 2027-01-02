using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Blitz;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.sts2.Core.Nodes.TopBar;
using EntryType = MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantEntryType;
using Status = MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantEntry.BlitzEntryStatus;

public static partial class MerchantQA
{
    private static async Task AimAtMerchant(FoulPotion potion)
    {
        var holder = Visible<NPotionHolder>().Single(h => h.Potion?.Model == potion);
        await Click(holder);
        var use = Visible<NPotionPopupButton>().Single(b => b.Name == "UseButton");
        Check(use.IsEnabled, "Native throw button enabled");
        if (Run.CurrentRoom is MerchantRoom && NMerchantRoom.Instance is NBlitzMerchantRoom)
        {
            var text = Visible<RichTextLabel>().Select(label => label.GetParsedText().ReplaceLineEndings("\n"));
            Check(text.Any(s => s.Contains("换取100金币。\n投向游商会立即开战，不会获得金币。")),
                "Potion popup warns that targeting the wandering merchant starts combat without gold");
            Snapshot("merchant-potion-popup");
        }
        // NPotionPopup checks the desktop mouse position on window-level
        // release. Drive its button locally without moving the real cursor.
        var pos = use.GetGlobalTransformWithCanvas() * (use.Size * .5f);
        View.PushInput(new InputEventMouseMotion { Position = pos, GlobalPosition = pos, Relative = Vector2.One }, true);
        await Wait(.15);
        var hit = View.GuiGetHoveredControl();
        Check(hit != null && (hit == use || use.IsAncestorOf(hit)), "Hovered the throw button");
        use.DebugPress();
        use.DebugRelease();
        await Wait(.3);
        Check(NTargetManager.Instance!.IsInSelection, "Aiming with the native potion selector");
    }

    private static async Task<CombatRoom> ThrowAtMerchant(FoulPotion potion, string snapshot,
        bool cancelFirst = false, MapCoord? at = null)
    {
        int gold = Hero.Gold;
        var aimPoint = Shop.MerchantButton.GetGlobalTransformWithCanvas() * (Shop.MerchantButton.Size * .5f);
        if (cancelFirst)
        {
            await AimAtMerchant(potion);
            foreach (bool down in new[] { true, false })
                View.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Position = aimPoint,
                    GlobalPosition = aimPoint, Pressed = down, ButtonMask = down ? MouseButtonMask.Right : 0 }, true);
            await Wait(.5);
            Check(!NTargetManager.Instance!.IsInSelection && Hero.Potions.Contains(potion) &&
                  Run.CurrentRoom is MerchantRoom && Hero.Gold == gold, "Cancel retained the potion and shop");
        }

        await AimAtMerchant(potion);
        View.PushInput(new InputEventMouseMotion { Position = aimPoint, GlobalPosition = aimPoint, Relative = Vector2.One }, true);
        await Wait(.3);
        Snapshot(snapshot + "-aim");
        await Click(Shop.MerchantButton, .35);
        Snapshot(snapshot + "-reaction");
        await Until(() => Run.CurrentRoom is CombatRoom && !Manager.IsChangingRooms, "merchant fight", 30);
        var room = (CombatRoom)Run.CurrentRoom!;
        var encounter = room.Encounter;
        Check(encounter.GetType().FullName == "WanderingMerchant.WanderingMerchantEncounter" &&
              encounter.Title.GetFormattedText() == "游商", $"Entered the 游商 encounter ({encounter.Id})");
        var history = Run.CurrentMapPointHistoryEntry!;
        Check(Run.CurrentMapCoord == (at ?? First) && Run.CurrentRoomCount == 2 &&
              history.Rooms is [{ RoomType: RoomType.Shop }, { RoomType: RoomType.Monster }] &&
              history.Rooms[1].ModelId == encounter.Id &&
              history.GetEntry(Hero.NetId).BlitzMerchantChoices.Count == 6,
            "Entered one combat on the shop floor with six recorded offers");
        Check(!Hero.Potions.Contains(potion) && Hero.Gold == gold &&
              history.GetEntry(Hero.NetId).PotionUsed.Count(id => id == potion.Id) == 1,
            "Consumed exactly one Foul Potion without the ordinary 100 gold");
        return room;
    }

    private static async Task<FoulPotion> VisitFirstShop()
    {
        await StartRun("1", save: true);
        await CheckOpeningMap(TutorialCase.Skip, First);
        await Approach("1", Dread ? [2, 2, 3] : [5, 6, 5], [First, Dread ? new(2, 12) : new(1, 10)]);
        await Travel(First);
        CheckRoom(First, Dread ? MapPointType.Monster : MapPointType.Unknown);
        await PotionCmd.TryToProcure<FoulPotion>(Hero);
        return Hero.Potions.OfType<FoulPotion>().Single();
    }

    private static async Task CheckMerchantRoomIcon(string snapshot, bool shop)
    {
        var button = Visible<NTopBarRoomIcon>().Single();
        var icon = button.GetNode<TextureRect>("Icon");
        var outline = icon.GetNode<TextureRect>("Outline");
        var point = shop ? MapPointType.Shop : MapPointType.Monster;
        var room = shop ? RoomType.Shop : RoomType.Monster;
        var cache = PreloadManager.Cache;
        Check(icon.IsVisibleInTree() && outline.IsVisibleInTree() &&
              icon.Texture == cache.GetCompressedTexture2D(ImageHelper.GetRoomIconPath(point, room, null)!) &&
              outline.Texture == cache.GetCompressedTexture2D(ImageHelper.GetRoomIconOutlinePath(point, room, null)!),
            $"{snapshot} expected {room} icon and outline, got {icon.Texture?.ResourcePath}, {outline.Texture?.ResourcePath}");

        var pos = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
        View.PushInput(new InputEventMouseMotion { Position = pos, GlobalPosition = pos, Relative = Vector2.One }, true);
        await Wait(.5);
        var hit = View.GuiGetHoveredControl();
        Check(hit == button || (hit != null && button.IsAncestorOf(hit)), $"Hovered the room icon in {snapshot}");
        string key = shop ? "ROOM_MERCHANT" : "ROOM_ENEMY";
        string Expected(string field) => new LocString("static_hover_tips", $"{key}.{field}").GetFormattedText();
        var title = Visible<NHoverTipSet>().SelectMany(t => t.FindChildren("Title", owned: false))
            .OfType<Label>().SingleOrDefault(t => t.IsVisibleInTree() && t.Text == Expected("title"));
        var body = title?.GetNode<RichTextLabel>("%Description");
        Snapshot(snapshot + "-room-tip");
        Check(body?.IsVisibleInTree() == true && body.Text == Expected("description"),
            $"{snapshot} expected {key} tooltip, got '{title?.Text}' / '{body?.Text}'");
        var away = new Vector2(50, 300);
        View.PushInput(new InputEventMouseMotion { Position = away, GlobalPosition = away, Relative = Vector2.One }, true);
    }

    private static async Task CheckChallenge()
    {
        var potion = await VisitFirstShop();
        await CheckMerchantRoomIcon("merchant-before-fight", shop: true);
        int gold = Hero.Gold, removals = Hero.ExtraFields.CardShopRemovalsUsed;
        await OpenShelf();
        Check(!potion.PassesCustomUsabilityCheck, "Cannot throw with the shelf open");
        if (Dread) await BuyRemoval(gold, removals);
        var shelf = Shelf();
        static string CursedOffer()
        {
            var entry = Stock.BlitzEntries.Single(e => e.IsCursed);
            return entry.Title.GetFormattedText() + entry.Description.GetFormattedText();
        }
        var originalOffer = CursedOffer();
        var startingDeck = ChallengeDeck();
        Snapshot("merchant-before-fight");
        await CloseShelf();
        var room = await ThrowAtMerchant(potion, "merchant", cancelFirst: Dread);
        var encounter = room.Encounter;
        await Until(ReadyForTurn, "merchant turn before checking the room icon");
        await CheckMerchantRoomIcon("merchant-fight", shop: false);
        await WinMerchantFight(room);
        await CheckVictorySave(room);

        async Task CheckVictoryTable(string snapshot)
        {
            await Until(() => NCombatRoom.Instance?.ProceedButton is { IsEnabled: true } ||
                              NMerchantRoom.Instance != null || Visible<NRewardsScreen>().Any(), "combat Proceed");
            await Wait(1);
            Check(NCombatRoom.Instance?.ProceedButton is { IsEnabled: true } button && button.IsVisibleInTree() &&
                  Run.CurrentRoom is CombatRoom { IsPreFinished: true } && NMerchantRoom.Instance == null &&
                  !Visible<NRewardsScreen>().Any() && !Map.IsOpen && !Map.IsTravelEnabled,
                "Victory paused on the battlefield with Proceed and no map travel");
            var proceed = NCombatRoom.Instance!.ProceedButton;
            Snapshot(snapshot + "-combat");
            await CheckMerchantRoomIcon(snapshot + "-combat", shop: false);
            Map.Open(false);
            await Wait(.5);
            Check(Map.IsOpen && !Map.IsTravelEnabled && !proceed.IsEnabled, "Map preview cannot bypass combat Proceed");
            CheckClearedMap(snapshot + "-map");
            Map.Close(false);
            await Until(() => proceed.IsEnabled, "combat Proceed after map preview");
            await Wait(.6);
            await Click(proceed);
            await Until(() => NMerchantRoom.Instance is NBlitzMerchantRoom ||
                              Visible<NRewardsScreen>().Any(), "table after victory");
            await Wait(1);
            Check(!Visible<NRewardsScreen>().Any() && !Visible<NRewardButton>().Any() &&
                  Run.CurrentRoom is CombatRoom { IsPreFinished: true } victory && victory.Encounter.Id == encounter.Id &&
                  Run.CurrentMapCoord == First && Hero.Gold == gold && !Hero.Potions.Any() && ChallengeDeck() == startingDeck,
                "Victory kept the finished combat and consumed potion, with no regular rewards");
            Check(Shelf() == shelf, $"Victory retained the six offers and pre-fight picks: {Shelf()}");
            Check(!Shop.Inventory.IsOpen && Shop.MerchantButton.IsEnabled && Shop.ProceedButton.IsEnabled &&
                  Shop.ProceedButton.IsVisibleInTree() && !Map.IsOpen && Map.IsTravelEnabled,
                "Victory left the table and Proceed available without opening the shelf");
            Snapshot(snapshot);
            await CheckMerchantRoomIcon(snapshot, shop: true);
            for (int i = 0; i < Stock.BlitzEntries.Count; i++)
            {
                var entry = Stock.BlitzEntries[i];
                var token = Shop.MerchantButton.GetNode<Sprite2D>($"%Token{i + 1}");
                Check(token.IsVisibleInTree() == entry.IsStocked && token.Texture == entry.SmallIcon,
                    $"Table slot {i + 1} matches {entry.MerchantEntryType} ({entry.Status})");
                if (!entry.IsStocked) continue;
                var point = token.GetGlobalTransformWithCanvas().Origin;
                View.PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point, Relative = Vector2.One }, true);
                await Wait(.1);
                var hovered = View.GuiGetHoveredControl();
                Check(hovered == Shop.MerchantButton || (hovered != null && Shop.MerchantButton.IsAncestorOf(hovered)),
                    $"Table button covers slot {i + 1} at {point}, hit {hovered?.Name}");
            }
        }

        await CheckVictoryTable("merchant-victory");
        if (Dread)
        {
            // Proceed must work before the first click on the table.
            await Click(Shop.ProceedButton);
            Check(Map.IsTravelEnabled && Modal == null && !Shop.Inventory.IsOpen && Shelf() == shelf,
                "Skipped all loot from the room");
            CheckClearedMap("merchant-direct-proceed");
            await Reload(First);
            await CheckVictoryTable("merchant-victory-reloaded");
            Check(Run.CurrentRoomCount == 1, "Victory save restored a single finished room");
        }

        // Aim at an actual token on the tabletop, not the former merchant's body.
        var token = Shop.MerchantButton.GetNode<Sprite2D>("%Token2");
        await Click(Shop.MerchantButton, position: token.GetGlobalTransformWithCanvas().Origin);
        CheckLootSlots(Dread ? 5 : 6);
        Snapshot("merchant-loot");
        var rare = Stock.BlitzEntries.OfType<BlitzMerchantUpgradedRareCardRewardEntry>().Single();
        var slot = Visible<NBlitzMerchantSlot>().Single(s => s.Entry == rare);
        var text = CursedOffer();
        Check(rare.IsCursed && slot.GetNode<GpuParticles2D>("%CursedVfx").IsVisibleInTree() &&
              text == originalOffer && text.Contains("稀有") && text.Contains("诅咒"), $"Kept the cursed rare offer: {text}");
        var pos = slot.Hitbox.GetGlobalTransformWithCanvas() * (slot.Hitbox.Size * .5f);
        View.PushInput(new InputEventMouseMotion { Position = pos, GlobalPosition = pos, Relative = Vector2.One }, true);
        await Wait(.5);
        Snapshot("merchant-loot-tip");

        if (!Dread) await BuyRemoval(gold, removals, remaining: 5);
        CheckLootSlots(5);
        await TakeLoot(EntryType.UpgradedRareCardReward, () => TakeCardRewards(1, upgradedRare: true));
        var claimed = Shelf();
        await CloseShelf();
        Snapshot("merchant-loot-closed");
        await OpenShelf();
        Check(Shelf() == claimed, "Reopening the spoils kept the removal and rare reward spent");
        CheckLootSlots(4);
        Snapshot("merchant-loot-reopened");

        await TakeLoot(EntryType.CardEnchant, EnchantDefend);
        await TakeLoot(EntryType.CardTransform, TransformStrike);
        await TakeLoot(EntryType.CardRewards, () => TakeCardRewards(2));
        if (!Dread) await TakeLoot(EntryType.Potions, TakePotions);
        Check(Stock.BlitzChoicesRemaining == (Dread ? 1 : 0) && Hero.Gold == gold &&
              Hero.ExtraFields.CardShopRemovalsUsed == removals && Hero.Deck.Cards.Count == StartingCards + 3,
            Dread ? "Skipped only potions after taking four spoils" : "Claimed all six spoils including the curse");
        var cards = ChallengeDeck();
        var potions = Hero.Potions.Select(p => p.Id).ToArray();
        int capacity = Hero.MaxPotionCount;
        Snapshot("merchant-claimed");
        await CloseShelf();
        await Click(Shop.ProceedButton);
        await Until(() => Map.IsOpen && Map.IsTravelEnabled, "map after spoils");
        Check(!Shop.Inventory.IsOpen && !Visible<NRewardsScreen>().Any(),
            "Proceed opened the map without another reward or shop");
        CheckClearedMap("merchant-after");
        await Travel(Next);
        bool InNormalCombat() => Run.CurrentRoom is CombatRoom { Encounter: not FakeMerchantEventEncounter } next &&
                                 next.Encounter.Id != encounter.Id;
        bool KeptLoot() => Hero.Gold == gold && Hero.MaxPotionCount == capacity &&
            Hero.ExtraFields.CardShopRemovalsUsed == removals && Hero.Potions.Select(p => p.Id).SequenceEqual(potions) &&
            ChallengeDeck() == cards && ReadDisplay() == null;
        Check(InNormalCombat() && KeptLoot(), "Reached the next normal combat with the spoils");
        Snapshot("merchant-next");
        await Reload(Next, "merchant-next");
        Check(InNormalCombat() && KeptLoot(),
            "Next-floor save kept the spoils, upgrades, enchantment, potion belt and retired shop");
        Snapshot("merchant-next-reloaded");
        await CheckLaterActs();
        await Game.ReturnToMainMenu();
        await Wait(1);
        await CheckNewRunAndLoss();
    }

    private static string ChallengeDeck() => string.Join(",", Hero.Deck.Cards.Select(c =>
        $"{c.Id}/{c.CurrentUpgradeLevel}/{c.Enchantment?.Id}/{c.Enchantment?.Amount}"));

    private static void CheckLootSlots(int remaining)
    {
        var slots = Visible<NBlitzMerchantSlot>().ToArray();
        var history = Run.CurrentMapPointHistoryEntry!.GetEntry(Hero.NetId).BlitzMerchantChoices;
        Check(Shop.Inventory.IsOpen && !Shop.ProceedButton.IsEnabled && slots.Length == 6 &&
              Stock.BlitzChoicesRemaining == remaining && Stock.BlitzEntries.Count(e => e.IsStocked) == remaining &&
              history.Count == 6 && Stock.BlitzEntries.All(entry =>
              {
                  var slot = slots.Single(s => s.Entry == entry);
                  bool used = entry.Status == Status.Used;
                  return (used || entry.IsStocked) && entry.Cost == 0 &&
                         (slot.Hitbox.MouseFilter == Control.MouseFilterEnum.Ignore) == used &&
                         history.Contains(entry.GenerateHistoryEntry(used));
              }), $"Six unique offers and history records, {remaining} free picks for {remaining} unclaimed slots");
    }

    private static async Task TakeLoot(EntryType type, Func<Task> pick)
    {
        var entry = Stock.BlitzEntries.Single(e => e.MerchantEntryType == type);
        var slot = Visible<NBlitzMerchantSlot>().Single(s => s.Entry == entry);
        int remaining = Stock.BlitzChoicesRemaining, curses = Hero.Deck.Cards.Count(c => c.Type == CardType.Curse);
        Check(entry.IsStocked && slot.Hitbox.IsEnabled, $"Taking {type} with {remaining} picks");
        await Click(slot.Hitbox);
        await pick();
        await Until(() => entry.Status == Status.Used && !Visible<NRewardsScreen>().Any(), $"settled {type}");
        await Wait(.7);
        Check(Hero.Deck.Cards.Count(c => c.Type == CardType.Curse) == curses + (entry.IsCursed ? 1 : 0),
            $"Claimed {type} with the original curse cost");
        CheckLootSlots(remaining - 1);
    }

    // These non-terminal reward screens belong to individual Blitz offers.
    // They must close back to the shelf after the last selection.
    private static async Task TakeCardRewards(int count, bool upgradedRare = false)
    {
        await Until(() => Visible<NRewardsScreen>().Any(), "merchant card offer");
        for (int left = count; left > 0; left--)
        {
            var offers = Visible<NRewardButton>().ToArray();
            Check(offers.Length == left && offers.All(b => b.Reward is CardReward), $"{left} card rewards left");
            await Click(offers[0]);
            await Until(() => Visible<NCardRewardSelectionScreen>().Any(), "merchant card choices");
            var pick = Visible<NGridCardHolder>().First(c => c.Hitbox.IsEnabled && c.CardModel != null);
            var card = pick.CardModel!;
            var id = card.Id;
            int owned = Hero.Deck.Cards.Count(c => c.Id == id);
            if (upgradedRare)
            {
                Check(card.Rarity == CardRarity.Rare && card.IsUpgraded, $"Offered upgraded rare {id}");
                Snapshot("merchant-loot-rare");
            }
            await Click(pick.Hitbox);
            await Until(() => !Visible<NCardRewardSelectionScreen>().Any() &&
                              Hero.Deck.Cards.Count(c => c.Id == id) == owned + 1, $"received {id}");
            Check(!upgradedRare || Hero.Deck.Cards.Any(c => c.Id == id && c.IsUpgraded), $"Picked {id}");
            await Wait(.6);
        }
    }

    private static async Task EnchantDefend()
    {
        await Until(() => Visible<NDeckEnchantSelectScreen>().Any(), "enchantment selection");
        var screen = Visible<NDeckEnchantSelectScreen>().Single();
        await Click(Visible<NGridCardHolder>().First(c => c.CardModel is DefendIronclad).Hitbox);
        Snapshot("merchant-loot-enchant");
        await Click(screen.GetNode<NConfirmButton>("%EnchantSinglePreviewContainer/Confirm"));
        var (nimble, amount) = BlitzRunModel.shopEnchantmentOptions.Single(o => o.Item1 is Nimble);
        await Until(() => !Visible<NDeckEnchantSelectScreen>().Any(), "applied enchantment");
        Check(Hero.Deck.Cards.Any(c => c is DefendIronclad && c.Enchantment?.Id == nimble.Id &&
            c.Enchantment.Amount == amount), $"Enchanted Defend with {nimble.Id} x {amount}");
    }

    private static async Task TransformStrike()
    {
        await Until(() => Visible<NDeckTransformSelectScreen>().Any(), "transform selection");
        var screen = Visible<NDeckTransformSelectScreen>().Single();
        var before = Hero.Deck.Cards.ToArray();
        await Click(Visible<NGridCardHolder>().First(c => c.CardModel is StrikeIronclad).Hitbox);
        Snapshot("merchant-loot-transform");
        await Click(screen.GetNode<NConfirmButton>("%PreviewContainer/Confirm"));
        await Until(() => !Visible<NDeckTransformSelectScreen>().Any() && Hero.Deck.Cards.Count == before.Length &&
                          before.OfType<StrikeIronclad>().Count() == Hero.Deck.Cards.OfType<StrikeIronclad>().Count() + 1,
            "transformed one Strike");
        Log($"Transformed a Strike into {Hero.Deck.Cards.Except(before).Single().Id}");
    }

    private static async Task TakePotions()
    {
        await Until(() => Visible<NRewardsScreen>().Any(), "merchant potion offer");
        for (int left = 2; left > 0; left--)
        {
            var offers = Visible<NRewardButton>().ToArray();
            Check(offers.Length == left && offers.All(b => b.Reward is PotionReward), $"{left} potion rewards left");
            await Click(offers[0]);
            await Until(() => Hero.Potions.Count() == 3 - left, "potion added to belt");
        }
    }
}
