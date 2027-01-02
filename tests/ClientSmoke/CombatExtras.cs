using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;

public static partial class MerchantQA
{
    private static async Task CheckCombatExtras()
    {
        var potion = await VisitFirstShop();
        int gold = Hero.Gold;
        string shelf = Shelf(), deck = ChallengeDeck();
        var room = await ThrowAtMerchant(potion, "extras");
        await Until(ReadyForTurn, "merchant ready", 30);
        var player = Hero.PlayerCombatState!;
        var merchant = room.CombatState.HittableEnemies.Single();
        bool HasSale() => Hero.Creature.Powers.Any(p => p.GetType().Name == "FirstThreeFreePower");

        async Task Play<T>(bool target, bool lethal = false) where T : CardModel
        {
            var card = room.CombatState.CreateCard<T>(Hero);
            await CardPileCmd.AddGeneratedCardToCombat(card, PileType.Hand, Hero);
            Check(card.TryManualPlay(target ? merchant : null), $"Queued {card.Id}");
            if (lethal)
                await Until(() => merchant.IsDead && !CombatManager.Instance.IsInProgress, "merchant defeated");
            else
                await Until(() => !player.Hand.Cards.Contains(card) &&
                    Manager.ActionExecutor.CurrentlyRunningAction == null && ReadyForTurn(), $"resolved {card.Id}");
        }

        async Task EndTurn()
        {
            int turn = player.TurnNumber;
            Manager.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(Hero, turn));
            await Until(() => player.TurnNumber > turn && ReadyForTurn(), $"finished turn {turn}");
        }

        await Play<ForbiddenGrimoire>(false);
        await Play<Royalties>(false);
        await EndTurn();
        Check(HasSale() && player.Energy == 4 && player.Hand.Cards.Count == 7, "First sale paid out");
        for (int i = 0; i < 5; i++) await Play<Shiv>(true);
        await Play<Whistle>(true);
        int hp = Hero.Creature.CurrentHp;
        Check(merchant.Monster!.NextMove.StateId == "STUNNED" && merchant.GetPowerAmount<StrengthPower>() == (Dread ? 12 : 9),
            "Whistle stunned the merchant on the last surcharge");
        await EndTurn();
        Check(merchant.Monster.NextMove.StateId == "SALE_MOVE" && Hero.Creature.CurrentHp == hp &&
              !HasSale() && merchant.GetPowerAmount<StrengthPower>() == 0 &&
              player.Energy == 3 && player.Hand.Cards.Count == 5,
            "Stun postponed the attack without renewing the sale or carrying over its Strength");
        for (int i = 0; i < 4; i++) await Play<Shiv>(true);
        Check(merchant.GetPowerAmount<StrengthPower>() == 0, "No surcharge after the sale expired");
        await EndTurn();
        Check(hp - Hero.Creature.CurrentHp == (Dread ? 12 : 10), "Delayed sale dealt base damage");
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), Hero.Creature, 250, Hero.Creature, null);
        await Play<TheHunt>(true, lethal: true);
        await CheckVictorySave(room);

        async Task CheckOffers(string label)
        {
            await Until(() => Visible<NRewardButton>().Count() == 3, label + " earned rewards");
            await Wait(.6);
            var offers = Visible<NRewardButton>().Select(b => b.Reward).ToArray();
            Check(offers.OfType<GoldReward>().Single().Amount == 30 && offers.OfType<CardRemovalReward>().Count() == 1 &&
                  offers.OfType<CardReward>().Count() == 1 && !Map.IsTravelEnabled &&
                  !NCombatRoom.Instance!.ProceedButton.IsEnabled && Hero.Gold == gold && ChallengeDeck() == deck,
                $"{label} offered only Royalties, Forbidden Grimoire and The Hunt");
            Snapshot("extras-" + label);
        }

        async Task ReturnToTable()
        {
            await Until(() => !Visible<NRewardsScreen>().Any() && NCombatRoom.Instance?.ProceedButton.IsEnabled == true,
                "combat Proceed after extra rewards");
            await Click(NCombatRoom.Instance!.ProceedButton);
            await Until(() => NMerchantRoom.Instance is NBlitzMerchantRoom, "table after extra rewards");
            Check(Shelf() == shelf && Stock.BlitzChoicesRemaining == 6 && Map.IsTravelEnabled,
                "Extra rewards left all six spoils intact");
        }

        await CheckOffers("victory");
        await Click(Visible<NProceedButton>().Single(b => b.IsEnabled && b.IsSkip));
        await ReturnToTable();
        Check(Hero.Gold == gold && ChallengeDeck() == deck, "Skipping extras kept the deck and gold unchanged");
        await Reload(First);
        await CheckOffers("reloaded");
        await Click(Visible<NRewardButton>().Single(b => b.Reward is GoldReward));
        await Until(() => Hero.Gold == gold + 30, "Royalties paid 30 gold");
        await Click(Visible<NRewardButton>().Single(b => b.Reward is CardRemovalReward));
        await Until(() => Visible<NDeckCardSelectScreen>().Any(), "Forbidden Grimoire removal");
        await Click(Visible<NGridCardHolder>().First(c => c.CardModel is StrikeIronclad).Hitbox);
        await Click(Visible<NConfirmButton>().Single(b => b.Name == "PreviewConfirm" && b.IsEnabled));
        await Until(() => Hero.Deck.Cards.Count == StartingCards - 1 && !Visible<NDeckCardSelectScreen>().Any(),
            "Forbidden Grimoire removed a card");
        await TakeCardRewards(1);
        await ReturnToTable();
        var claimed = ChallengeDeck();
        Check(Hero.Gold == gold + 30 && Hero.Deck.Cards.Count == StartingCards && claimed != deck,
            "All three extra rewards settled exactly once");
        await Click(Shop.ProceedButton);
        await Until(() => Map.IsOpen && Map.IsTravelEnabled, "travel after extra rewards");
        await Travel(Next);
        await Reload(Next);
        Check(Hero.Gold == gold + 30 && ChallengeDeck() == claimed && !Visible<NRewardsScreen>().Any(),
            "Next-floor save retained the earned gold, removal and card");
    }
}
