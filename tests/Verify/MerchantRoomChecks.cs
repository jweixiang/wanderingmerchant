using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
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
        CheckMerchantChallenge();
    });

    private static void CheckMerchantChallenge()
    {
        CheckMerchantScaling();
        WithStockSession("1", (run, sync, selector) =>
        {
            RunManager.Instance.GenerateMap().GetAwaiter().GetResult();
            run.AddVisitedMapCoord(Journey.GetDisplay()!.Stops[0]);
            var original = run.CurrentMapPoint!.PointType;
            var (shop, stock) = EnterMerchant(run, sync);
            var target = MerchantChallenge.Target(shop, false);
            Check(target == shop && MerchantChallenge.Target(shop, true) == null
                && MerchantChallenge.Target(new MerchantRoom(), false) == null && MerchantChallenge.Target(null, false) == null,
                "Foul Potion should only challenge the travelling merchant outside combat");
            Check(stock.TryBeginPurchase(), "Expected to lock the merchant inventory");
            try { Check(!target!.BeginChallenge(), "A throw interrupted an in-flight purchase"); }
            finally { stock.EndPurchase(); }
            selector.PrepareToSelect(new int[] { 0 });
            Check(sync.PurchaseLocalEntry(stock.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single())
                .GetAwaiter().GetResult(), "Pre-combat removal failed");
            var originalShelf = stock.BlitzEntries.Select(e => (e.MerchantEntryType, e.GenerateHistoryEntry(false).modelId, e.Status)).ToArray();
            Check(target!.BeginChallenge() && !target.BeginChallenge(), "Expected exactly one merchant challenge");

            var combat = MerchantChallenge.CreateCombat(run);
            Check(combat.Encounter is WanderingMerchantEncounter { IsMutable: true } && combat.RoomType == RoomType.Monster
                && combat.ShouldCreateCombat && !combat.IsPreFinished && !combat.ShouldResumeParentEventAfterCombat
                && combat.ParentEventId == null && combat.ExtraRewards.Count == 0,
                "Expected a standalone wandering merchant fight");
            LeaveMerchant(run, sync, shop);
            var saved = combat.ToSerializable();
            Check(!saved.IsPreFinished && saved.EncounterState.ContainsKey("shelf") && BoundInventories(sync).Count == 0,
                "The stock must already be captured but unavailable during combat");

            CheckMerchantMoves(run, combat);
            var native = ModelDb.Encounter<FakeMerchantEventEncounter>().ToMutable();
            native.GenerateMonstersWithSlots(run);
            Check(native.MonstersWithSlots.Single().Item1 is FakeMerchantMonster && native.Id != combat.Encounter.Id,
                "The original fake merchant event must keep its own encounter and monster");

            // A save at the rewards screen must not reopen the shop or resume the fake merchant event.
            combat.MarkPreFinished();
            var restored = CombatRoom.FromSerializable(RoundTrip(combat.ToSerializable()), run);
            Check(restored.IsPreFinished && restored.Encounter is WanderingMerchantEncounter
                && !restored.ShouldResumeParentEventAfterCombat && restored.ParentEventId == null
                && Journey.ResolveEntry(original, restored) == original,
                "Reloading the merchant fight lost the rewards room or restored a parent event");
            run.PushRoom(restored);
            restored.OfferRoomEndRewards().GetAwaiter().GetResult();
            Check(BoundInventories(sync).Count == 0, "Victory opened the shelf before Proceed");
            MerchantLoot.ReturnToStall(restored).GetAwaiter().GetResult();
            var loot = sync.GetLocalInventory();
            var removal = loot.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single();
            Check(loot.BlitzChoicesRemaining == 5 && originalShelf.SequenceEqual(loot.BlitzEntries.Select(e =>
                (e.MerchantEntryType, e.GenerateHistoryEntry(false).modelId, e.Status))) &&
                !sync.PurchaseLocalEntry(removal).GetAwaiter().GetResult(),
                "Victory did not unlock the same shelf or revived the claimed removal");
            Check(SaveManager.Instance.SeenFtue("merchant_ftue"), "Victory should bypass the merchant tutorial");
            // The offline fixture has no CombatManager turn loop to cancel.
            // Exercise just the mod's exit callback here, and real travel in QA.
            MerchantLoot.Close(restored);
            Check(BoundInventories(sync).Count == 0 && LeavingPlayers(sync).Count == 0 &&
                run.CurrentMapPointHistoryEntry!.GetEntry(run.Players.Single().NetId).BlitzMerchantChoices.Count == 6,
                "Leaving the loot kept a merchant session or duplicated history");
        });
        Console.WriteLine("Merchant challenge: sale cycle, saved stock, victory loot and clean departure");
        CheckLoot();
    }

    private static void CheckMerchantScaling()
    {
        var acts = new[]
        {
            (Hp: 96, ToughHp: 106, Sale: 10, Extra: 3, Block: 6, Change: 4, Energy: 1, Draw: 2),
            (Hp: 145, ToughHp: 160, Sale: 14, Extra: 4, Block: 10, Change: 6, Energy: 1, Draw: 3),
            (Hp: 230, ToughHp: 250, Sale: 18, Extra: 4, Block: 14, Change: 8, Energy: 2, Draw: 3)
        };
        var seenMoves = new HashSet<MoveState>(ReferenceEqualityComparer.Instance);
        for (int ascension = 0; ascension <= 10; ascension++)
        {
            var run = CreateRun("1", ascension);
            int bonus = ascension >= 9 ? 1 : 0;
            for (int act = 0; act < acts.Length; act++)
            {
                var row = acts[act];
                string label = $"Act {act + 1} A{ascension}";
                var terms = MerchantTerms.For(act, ascension);
                Check(terms.Hp == (ascension >= 8 ? row.ToughHp : row.Hp) &&
                    terms.SaleDamage == row.Sale + 2 * bonus && terms.Surcharge == (ascension >= 9 ? 4 : row.Extra) &&
                    terms.Block == row.Block && terms.ChangeDamage == row.Change + bonus &&
                    terms.Energy == row.Energy && terms.Draw == row.Draw, $"{label}: incorrect merchant terms {terms}");

                run.CurrentActIndex = act;
                var moves = CheckMerchantMoves(run, MerchantChallenge.CreateCombat(run));
                Check(moves.All(seenMoves.Add), $"{label}: merchant move state was reused across encounters");
            }
            Check(MerchantTerms.For(-1, ascension) == MerchantTerms.For(0, ascension) &&
                MerchantTerms.For(3, ascension) == MerchantTerms.For(2, ascension),
                $"A{ascension}: out-of-range acts should use the nearest merchant terms");
        }
        Console.WriteLine("Merchant combat: 3 acts x A0-A10, HP, intents, stun, extra turns, repeated and automatic plays, surcharge cap and Strength cleanup");
    }

    private static MoveState[] CheckMerchantMoves(RunState run, CombatRoom combat)
    {
        // Native turn hooks and attack previews need a local player in this combat.
        var hero = run.Players.Single();
        var previousId = LocalContext.NetId;
        var previousCombatId = hero.Creature.CombatId;
        var previousState = hero.PlayerCombatState;
        // Without a turn state the engine skips combat hooks. Use the native
        // starting state without starting the action queue or the scene loop.
        var manager = CombatManager.Instance;
        var turn = AccessTools.Field(typeof(CombatManager), "_turnState");
        var previousTurn = turn.GetValue(manager);
        combat.CombatState.AddPlayer(hero);
        try
        {
            turn.SetValue(manager, Activator.CreateInstance(turn.FieldType, combat.CombatState));
            LocalContext.NetId = hero.NetId;
            hero.ResetCombatState();
            return CheckMerchantCycle(run, combat);
        }
        finally
        {
            turn.SetValue(manager, previousTurn);
            LocalContext.NetId = previousId;
            combat.CombatState.RemoveCreature(hero.Creature);
            hero.Creature.CombatId = previousCombatId;
            Set(hero, "<PlayerCombatState>k__BackingField", previousState);
            manager.History.Clear();
        }
    }

    private static MoveState[] CheckMerchantCycle(RunState run, CombatRoom combat)
    {
        var encounter = combat.Encounter;
        var canonical = encounter.AllPossibleMonsters.Single();
        var assets = canonical.AssetPaths.ToHashSet();
        encounter.GenerateMonstersWithSlots(run);
        var (merchant, slot) = encounter.MonstersWithSlots.Single();
        Check(merchant is WanderingMerchantMonster { IsMutable: true } && merchant.CanonicalInstance == canonical &&
            assets.Contains(MerchantVisuals.SkeletonPath) && merchant.AssetPaths.Contains(MerchantVisuals.SkeletonPath),
            "The wandering merchant needs its own mutable model and preloadable visuals");

        var terms = MerchantTerms.For(run.CurrentActIndex, run.AscensionLevel);
        var enemy = combat.CombatState.CreateCreature(merchant, CombatSide.Enemy, slot);
        combat.CombatState.AddCreature(enemy);
        merchant.SetUpForCombat();
        var machine = merchant.MoveStateMachine!;
        var moves = machine.States.Values.OfType<MoveState>().ToArray();
        string label = $"Act {run.CurrentActIndex + 1} A{run.AscensionLevel}";
        Check(enemy.Monster == merchant && enemy.CurrentHp == terms.Hp && enemy.MaxHp == terms.Hp,
            $"{label}: wrong initial merchant HP");
        Check(moves.Length == 3 && moves.SelectMany(m => m.Intents).SelectMany(i => i.AssetPaths).All(assets.Contains),
            $"{label}: expected three moves with all intent assets available before spawning");

        // Advance the native state machine without playing animations or executing attacks.
        var player = run.Players.Single().Creature;
        merchant.RollMove([player]);
        void Advance()
        {
            machine.OnMovePerformed(merchant.NextMove);
            merchant.RollMove([player]);
        }
        var opener = merchant.NextMove;
        Check(opener is { StateId: "CHANGE_MOVE", Intents: [MultiAttackIntent { Repeats: 3 } change,
                WanderingMerchantMonster.SaleDebuffIntent { IntentType: IntentType.Debuff } warning] } &&
            warning.GetAnimation([player], enemy) == new DebuffIntent(false).GetAnimation([player], enemy) &&
            change.DamageCalc?.Invoke() == terms.ChangeDamage && !player.HasPower<FirstThreeFreePower>() &&
            !enemy.HasPower<FirstThreeFreePower>(),
            $"{label}: the opening attack must announce a future sale");

        // Apply the buff at the end of Change, then cross the enemy/player
        // boundary. It must survive that boundary without paying out early.
        var hero = run.Players.Single();
        var state = combat.CombatState;
        FirstThreeFreePower GiveChange()
        {
            state.CurrentSide = CombatSide.Enemy;
            var tag = PowerCmd.Apply<FirstThreeFreePower>(new ThrowingPlayerChoiceContext(), player,
                MerchantTerms.FreeCards, enemy, null).GetAwaiter().GetResult()
                ?? throw new InvalidOperationException($"{label}: player did not receive the sale");
            Hook.AfterSideTurnEnd(state, CombatSide.Enemy, [enemy]).GetAwaiter().GetResult();
            Check(player.GetPower<FirstThreeFreePower>() == tag && tag.Applier == enemy &&
                !enemy.HasPower<FirstThreeFreePower>() && tag.DisplayAmount == 3 && tag.CardsPlayed == 0 &&
                tag.Type == PowerType.Buff && tag.StackType == PowerStackType.Counter &&
                tag.ModifyHandDraw(hero, 5) == 5, $"{label}: sale started or expired during Change");
            Advance();
            Check(merchant.NextMove is { StateId: "SALE_MOVE", Intents: [SingleAttackIntent sale] } &&
                sale.DamageCalc?.Invoke() == terms.SaleDamage, $"{label}: wrong sale attack");
            return tag;
        }

        void StartPlayerTurn(bool expectBonus)
        {
            state.CurrentSide = CombatSide.Player;
            int energy = hero.PlayerCombatState!.Energy;
            Hook.AfterEnergyReset(state, hero).GetAwaiter().GetResult();
            decimal draw = Hook.ModifyHandDraw(state, hero, 5, out _);
            Check(hero.PlayerCombatState.Energy == energy + (expectBonus ? terms.Energy : 0) &&
                draw == 5 + (expectBonus ? terms.Draw : 0),
                $"{label}: incorrect sale energy or draw during {merchant.NextMove.StateId} (bonus expected: {expectBonus})");
        }

        var offer = GiveChange();
        // A previous Restock may already have granted permanent Strength.
        const int permanent = 1;
        ModelDb.Power<StrengthPower>().ToMutable(0).ApplyInternal(enemy, permanent, true);
        var attack = (SingleAttackIntent)merchant.NextMove.Intents.Single();
        void Play(int index = 0, bool automatic = false)
        {
            offer.BeforeCardPlayed(new CardPlay
            {
                Player = hero, Card = hero.Deck.Cards.First(), Target = enemy,
                Resources = default, ResultPile = PileType.Discard,
                IsAutoPlay = automatic, PlayIndex = index, PlayCount = automatic ? 2 : 1
            }).GetAwaiter().GetResult();
        }
        Play();
        Check(offer.CardsPlayed == 0, $"{label}: an enemy-side play counted towards the sale");
        StartPlayerTurn(expectBonus: true);
        // Stun replaces the intent. Further plays, including those on an extra
        // turn, still count until the merchant spends his turn stunned.
        for (int i = 0; i < 3; i++) Play();
        CreatureCmd.Stun(enemy).GetAwaiter().GetResult();
        Check(merchant.NextMove.StateId == "STUNNED", $"{label}: stun did not interrupt the sale attack");
        Play();
        Check(offer.CardsPlayed == 4 && enemy.GetPowerAmount<SaleStrengthPower>() == terms.Surcharge,
            $"{label}: stun stopped the sale counter or surcharge");
        Hook.AfterSideTurnEnd(state, CombatSide.Player, [player]).GetAwaiter().GetResult();
        StartPlayerTurn(expectBonus: false);
        Play();
        Check(player.GetPower<FirstThreeFreePower>() == offer && offer.CardsPlayed == 5 &&
            enemy.GetPowerAmount<StrengthPower>() == permanent + 2 * terms.Surcharge,
            $"{label}: extra turn reset the stunned merchant's sale");
        Hook.AfterSideTurnEnd(state, CombatSide.Player, [player]).GetAwaiter().GetResult();
        state.CurrentSide = CombatSide.Enemy;
        merchant.NextMove.PerformMove([player]).GetAwaiter().GetResult();
        Hook.AfterSideTurnEnd(state, CombatSide.Enemy, [enemy]).GetAwaiter().GetResult();
        Check(!player.HasPower<FirstThreeFreePower>() && !enemy.HasPower<SaleStrengthPower>() &&
            enemy.GetPowerAmount<StrengthPower>() == permanent, $"{label}: sale survived the stunned turn");
        Advance();
        StartPlayerTurn(expectBonus: false);
        Check(merchant.NextMove.StateId == "SALE_MOVE" && !player.HasPower<FirstThreeFreePower>() &&
            attack.GetTotalDamage([player], enemy) == terms.SaleDamage + permanent,
            $"{label}: resumed attack should have no tag or surcharge");
        Advance();
        Check(merchant.NextMove.StateId == "RESTOCK_MOVE", $"{label}: resumed attack did not lead to Restock");
        Advance();
        Check(merchant.NextMove == opener, $"{label}: no Change after interrupted sale");

        offer = GiveChange();
        StartPlayerTurn(expectBonus: true);
        int[] charges = [0, 0, 0, 0, 1, 2, 3, 3];
        int previousDamage = 0;
        for (int cards = 0; cards < charges.Length; cards++)
        {
            // An automatic play and its repeat straddle the free/paid boundary.
            if (cards is 3 or 4) Play(cards - 3, automatic: true);
            else if (cards > 0) Play();
            int temporary = charges[cards] * terms.Surcharge;
            Check(offer.DisplayAmount == Math.Max(0, 3 - cards) && offer.CardsPlayed == Math.Min(cards, 6),
                $"{label}: wrong sale counter after {cards} cards");
            Check(!player.HasPower<SaleStrengthPower>() && enemy.GetPowerAmount<SaleStrengthPower>() == temporary &&
                enemy.GetPowerAmount<StrengthPower>() == permanent + temporary,
                $"{label}: wrong temporary or total Strength after {cards} cards");
            int damage = attack.GetTotalDamage([player], enemy);
            Check(attack.DamageCalc?.Invoke() == terms.SaleDamage && damage == terms.SaleDamage + permanent + temporary,
                $"{label}: Strength must modify the base attack exactly once after {cards} cards");
            if (cards >= 4)
                Check(damage - 5 < previousDamage, $"{label}: a 5-Block Defend must still mitigate damage on play {cards}");
            previousDamage = damage;
        }
        Hook.AfterSideTurnEnd(state, CombatSide.Player, [player]).GetAwaiter().GetResult();
        state.CurrentSide = CombatSide.Enemy;
        Check(player.GetPower<FirstThreeFreePower>() == offer &&
            enemy.GetPower<SaleStrengthPower>() is { IsVisible: false } bonus && bonus.Amount == 3 * terms.Surcharge &&
            enemy.GetPower<StrengthPower>() is { IsVisible: true } strength && strength.Amount == permanent + bonus.Amount &&
            attack.GetTotalDamage([player], enemy) == terms.SaleDamage + strength.Amount,
            $"{label}: the player turn ended without the expected Strength for the sale attack");
        Hook.AfterSideTurnEnd(state, CombatSide.Enemy, [enemy]).GetAwaiter().GetResult();
        Check(!enemy.HasPower<SaleStrengthPower>() && enemy.GetPowerAmount<StrengthPower>() == permanent,
            $"{label}: the merchant turn must remove only the sale's temporary Strength");
        Advance();
        state.CurrentSide = CombatSide.Player;
        Check(!player.HasPower<FirstThreeFreePower>() && offer.ModifyHandDraw(hero, 5) == 5,
            $"{label}: sale carried over to restock");
        Check(merchant.NextMove is { StateId: "RESTOCK_MOVE", Intents: [DefendIntent, BuffIntent] },
            $"{label}: the merchant should restock after the sale");
        Advance();
        Check(merchant.NextMove == opener && !player.HasPower<FirstThreeFreePower>() &&
            attack.DamageCalc?.Invoke() == terms.SaleDamage, $"{label}: wrong return to Change");
        return moves;
    }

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
