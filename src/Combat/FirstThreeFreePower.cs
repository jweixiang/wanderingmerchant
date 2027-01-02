using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

namespace WanderingMerchant;

internal sealed class FirstThreeFreePower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    internal int CardsPlayed { get; private set; }
    private bool _playerTurnEnded;
    private WanderingMerchantMonster? Merchant => IsMutable ? Applier?.Monster as WanderingMerchantMonster : null;
    private MerchantTerms? NewSale(Player player) => !_playerTurnEnded && player.Creature == Owner &&
        CombatState.CurrentSide == CombatSide.Player ? Merchant?.Terms : null;

    // Zero free plays is when the surcharge begins. Keep the power alive
    // through the attack instead of consuming its last stack.
    public override int DisplayAmount => Math.Max(0, MerchantTerms.FreeCards - CardsPlayed);
    public override Color AmountLabelColor => DisplayAmount > 0 ? base.AmountLabelColor : _debuffAmountLabelColor;

    public override LocString Description
    {
        get
        {
            var terms = Merchant?.Terms ?? MerchantTerms.For(0, 0);
            var text = base.Description;
            text.Add("Energy", terms.Energy);
            text.Add("Draw", terms.Draw);
            text.Add("Start", MerchantTerms.FreeCards + 1);
            text.Add("Step", terms.Surcharge);
            text.Add("Cap", terms.Surcharge * MerchantTerms.MaxCharges);
            return text;
        }
    }

    // Give Change applies the buff on the enemy turn. Pay out only when
    // the player's next regular turn starts, after the normal energy reset.
    public override Task AfterEnergyReset(Player player) =>
        NewSale(player) is { } sale ? PlayerCmd.GainEnergy(sale.Energy, player) : Task.CompletedTask;

    public override decimal ModifyHandDraw(Player player, decimal count) =>
        count + (NewSale(player)?.Draw ?? 0);

    public override async Task BeforeCardPlayed(CardPlay cardPlay)
    {
        if (cardPlay.Player.Creature != Owner || CombatState.CurrentSide != CombatSide.Player
            || Merchant is not { } merchant
            || CardsPlayed >= MerchantTerms.FreeCards + MerchantTerms.MaxCharges) return;

        CardsPlayed++;
        if (CardsPlayed > MerchantTerms.FreeCards)
            await PowerCmd.Apply<SaleStrengthPower>(new ThrowingPlayerChoiceContext(),
                merchant.Creature, merchant.Terms.Surcharge, merchant.Creature, null);
        InvokeDisplayAmountChanged();
    }

    // Keep the tag through Change and any extra player turns. The next
    // enemy turn ends the sale even if stun replaced the merchant's attack.
    public override Task AfterSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side,
        IEnumerable<Creature> creatures)
    {
        if (side == CombatSide.Player) _playerTurnEnded = true;
        return side == CombatSide.Enemy && _playerTurnEnded ? PowerCmd.Remove(this) : Task.CompletedTask;
    }
}

// The player's sale tag explains the rule. The merchant's Strength icon
// shows his total. Let the game remove only this grant at the end of the
// merchant's turn. The base title and tips expect a card, potion or relic.
internal sealed class SaleStrengthPower : TemporaryStrengthPower
{
    public override AbstractModel OriginModel => ModelDb.Power<FirstThreeFreePower>();
    public override LocString Title => ModelDb.Power<FirstThreeFreePower>().Title;
    protected override IEnumerable<IHoverTip> ExtraHoverTips => [];
    protected override bool IsVisibleInternal => false;
}
