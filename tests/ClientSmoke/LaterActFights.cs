using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Dread.Dominions;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Saves;

public static partial class MerchantQA
{
    private static async Task CheckLaterActFights()
    {
        // A victory retires the merchant for the whole run. Use a fresh run for each act.
        foreach (int act in new[] { 2, 3 })
        {
            await StartRun("1", save: true);
            if (act == 2) await CheckOpeningMap(TutorialCase.Skip, First);
            for (int number = 2; number <= act; number++)
            {
                await Manager.EnterNextAct();
                await Until(() => Map.IsOpen && Map.IsTravelEnabled, $"act {number} map");
                await Wait(5.5);
                Check(Run.CurrentActIndex == number - 1 && Run.CurrentRoom is MapRoom,
                    $"Reached act {number} before defeating the merchant");
                await Travel(Run.Map!.StartingMapPoint.coord);
            }

            var name = $"merchant-act-{act}";
            var (stops, met) = Display();
            var stop = stops.First();
            var point = Run.Map!.GetPoint(stop)!;
            var trail = new int[stop.row - 1];
            for (var cursor = point; cursor.coord.row > 1;)
            {
                cursor = cursor.parents.MinBy(p => p.coord.col)!;
                trail[cursor.coord.row - 1] = cursor.coord.col;
            }
            Check(met == null, $"Act {act} merchant is still available at {stop}");
            await Approach("1", trail, stops, name + "-route");
            await Travel(stop);
            CheckRoom(stop, point.PointType);
            var shelf = Shelf();
            int gold = Hero.Gold;
            await PotionCmd.TryToProcure<FoulPotion>(Hero);
            var room = await ThrowAtMerchant(Hero.Potions.OfType<FoulPotion>().Single(), name, at: stop);
            await CheckLaterSale(room, act, name);

            await Until(() => room.IsPreFinished && SaveManager.Instance.CurrentRunSaveTask == null &&
                NCombatRoom.Instance?.ProceedButton is { IsEnabled: true }, "finished combat and save");
            var saved = SaveManager.Instance.LoadRunSave();
            Check(saved.Success && saved.SaveData is { PreFinishedRoom: { IsPreFinished: true } victory } run &&
                  run.VisitedMapCoords.Last() == stop && victory.EncounterId == room.Encounter.Id &&
                  victory.EncounterState?.ContainsKey("shelf") == true &&
                  run.MapPointHistory[act - 1].Last().GetEntry(Hero.NetId).BlitzMerchantChoices.Count == 6,
                $"Act {act} victory autosave contains the six offers at {stop}");
            File.Copy(SavePath, Path.Combine(Work, "evidence", name + "-victory.save"));
            await Click(NCombatRoom.Instance!.ProceedButton);
            await Until(() => NMerchantRoom.Instance is NBlitzMerchantRoom, "later-act loot table");
            Check(Shelf() == shelf && Hero.Gold == gold && !Hero.Potions.Any() && !Visible<NRewardsScreen>().Any(),
                $"Act {act} retained the original six offers without gold or regular rewards");
            await OpenShelf();
            CheckLootSlots(6);
            Snapshot(name + "-loot");
            await CloseShelf();
            await Click(Shop.ProceedButton);
            await Until(() => Map.IsOpen && Map.IsTravelEnabled, "map after later-act loot");
            CheckClearedMap(name + "-cleared");
            await Game.ReturnToMainMenu();
            await Wait(1);
        }
    }

    private static async Task CheckLaterSale(CombatRoom room, int act, string name)
    {
        if (Run.Dominion is KnowledgeDemonDominion)
        {
            await Until(() => Visible<NChooseACardSelectionScreen>().Any() &&
                Visible<NGridCardHolder>().Any(c => c.CardModel is Sloth && c.Hitbox.IsEnabled), "Dominion choice");
            await Wait(.6);
            await Click(Visible<NGridCardHolder>().Single(c => c.CardModel is Sloth).Hitbox);
        }
        await Until(ReadyForTurn, "later-act merchant ready");
        var merchant = room.CombatState.HittableEnemies.Single();
        var monster = merchant.Monster!;
        var player = Hero.PlayerCombatState!;
        var hero = Hero.Creature;
        int hp = act == 2 ? (Dread ? 160 : 145) : (Dread ? 250 : 230);
        int permanent = Run.Dominion is TestSubjectDominion ? 3 : 0;
        int change = (act == 2 ? 6 : 8) + (Dread ? 1 : 0) + permanent;
        int sale = (act == 2 ? 14 : 18) + (Dread ? 2 : 0) + permanent;
        const int step = 4;
        int energy = act == 2 ? 4 : 5;
        int block = act == 2 ? 10 : 14;
        Check(merchant.CurrentHp == hp && merchant.MaxHp == hp && monster.NextMove.StateId == "CHANGE_MOVE" &&
              merchant.GetPowerAmount<StrengthPower>() == permanent,
            $"Act {act} merchant {merchant.CurrentHp}/{merchant.MaxHp} HP, starting Strength {permanent}");
        Snapshot(name + "-change");
        // A starter deck can die to both unblocked moves in Dread. Preserve all damage modifiers.
        if (hero.CurrentHp <= 3 * change + sale + 3 * step)
            await CreatureCmd.GainMaxHp(hero, 30);

        async Task EndTurn()
        {
            int turn = player.TurnNumber;
            Manager.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(Hero, turn));
            await Until(() => player.TurnNumber > turn && ReadyForTurn(), $"act {act} turn {turn} ended");
        }

        static bool IsSale(PowerModel power) => power.GetType().FullName == "WanderingMerchant.FirstThreeFreePower";
        int before = hero.CurrentHp;
        await EndTurn();
        var offer = hero.Powers.Single(IsSale);
        Check(before - hero.CurrentHp == 3 * change && player.Energy == energy && player.Hand.Cards.Count == 8,
            $"Act {act} Change dealt {before - hero.CurrentHp} HP, Sale gave {player.Energy} energy and {player.Hand.Cards.Count} cards");
        before = hero.CurrentHp;

        void CheckSale(int plays)
        {
            int extra = Math.Clamp(plays - 3, 0, 3) * step;
            int strength = merchant.GetPowerAmount<StrengthPower>();
            int damage = ((AttackIntent)monster.NextMove.Intents[0]).GetTotalDamage([hero], merchant);
            Check(monster.NextMove.StateId == "SALE_MOVE" && ReferenceEquals(offer, hero.Powers.Single(IsSale)) &&
                  offer.DisplayAmount == Math.Max(3 - plays, 0) && strength == permanent + extra &&
                  damage == sale + extra && hero.CurrentHp == before,
                $"Act {act} after {plays} plays, free {offer.DisplayAmount}, Strength {strength}, intent {damage}");
        }

        async Task PlayShiv(int plays)
        {
            var shiv = room.CombatState.CreateCard<Shiv>(Hero);
            await CardPileCmd.AddGeneratedCardToCombat(shiv, PileType.Hand, Hero);
            int health = merchant.CurrentHp;
            Check(shiv.TryManualPlay(merchant), $"Queued Shiv {plays}");
            await Until(() => merchant.CurrentHp < health && Manager.ActionExecutor.CurrentlyRunningAction == null &&
                            ReadyForTurn(), $"Shiv {plays} resolved");
            CheckSale(plays);
        }

        async Task ExtraTurn(int plays)
        {
            await EndTurn();
            Check(CombatManager.Instance.PlayersTakingExtraTurn.Contains(Hero) &&
                  player.Energy == 3 && player.Hand.Cards.Count == 5,
                $"Act {act} extra turn {plays / 2} has {player.Energy} energy and {player.Hand.Cards.Count} cards");
            CheckSale(plays);
            Snapshot($"{name}-extra-{plays / 2}");
        }

        CheckSale(0);
        Snapshot(name + "-sale");
        // Carry one free play into the first extra turn, and one surcharge into the second.
        var context = new ThrowingPlayerChoiceContext();
        await PowerCmd.Apply<ExtraTurnPower>(context, hero, 2, hero, null);
        await PlayShiv(1);
        await PlayShiv(2);
        await ExtraTurn(2);

        // One automatically played Shiv and its native replay span the free-play threshold.
        await PowerCmd.Apply<DuplicationPower>(context, hero, 1, hero, null);
        var replay = room.CombatState.CreateCard<Shiv>(Hero);
        await CardPileCmd.AddGeneratedCardToCombat(replay, PileType.Hand, Hero);
        await CardCmd.AutoPlay(context, replay, merchant);
        var plays = CombatManager.Instance.History.CardPlaysFinished.Select(e => e.CardPlay)
            .Where(p => p.Card == replay).ToArray();
        Check(plays is [{ IsAutoPlay: true, IsFirstInSeries: true }, { IsLastInSeries: true }],
            $"Act {act} auto-played one Shiv twice as plays 3 and 4");
        CheckSale(4);
        await ExtraTurn(4);
        for (int i = 5; i <= 7; i++) await PlayShiv(i);
        await Wait(1.3);
        Snapshot(name + "-cap");
        await EndTurn();
        Check(before - hero.CurrentHp == sale + 3 * step && monster.NextMove.StateId == "RESTOCK_MOVE" &&
              !hero.Powers.Any(IsSale) && merchant.GetPowerAmount<StrengthPower>() == permanent &&
              !merchant.Powers.Any(p => p.GetType().FullName == "WanderingMerchant.SaleStrengthPower") &&
              player.Energy == 3 && player.Hand.Cards.Count == 5,
            $"Act {act} Sale dealt {before - hero.CurrentHp} HP, offer removed, Strength back to {permanent}");
        Snapshot(name + "-recovered");
        await EndTurn();
        Check(monster.NextMove.StateId == "CHANGE_MOVE" && merchant.Block == block &&
              merchant.GetPowerAmount<StrengthPower>() == permanent + 1,
            $"Act {act} Restock gave {block} Block and 1 permanent Strength");

        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), hero, 300, hero, null);
        var final = room.CombatState.CreateCard<Shiv>(Hero);
        await CardPileCmd.AddGeneratedCardToCombat(final, PileType.Hand, Hero);
        Check(final.TryManualPlay(merchant), "Queued finishing Shiv");
        await Until(() => merchant.IsDead && !CombatManager.Instance.IsInProgress, "later-act merchant defeated");
    }
}
