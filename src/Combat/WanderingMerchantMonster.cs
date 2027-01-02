using MegaCrit.Sts2.Core.Animation;
using MegaCrit.Sts2.Core.Audio;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace WanderingMerchant;

internal sealed class WanderingMerchantMonster : MonsterModel
{
    internal MerchantTerms Terms { get; private set; } = MerchantTerms.For(0, 0);

    internal static WanderingMerchantMonster CreateForRun(IRunState? run)
    {
        var merchant = (WanderingMerchantMonster)ModelDb.Monster<WanderingMerchantMonster>().ToMutable();
        if (run != null) merchant.Terms = MerchantTerms.For(run.CurrentActIndex, run.AscensionLevel);
        return merchant;
    }

    public override int MinInitialHp => Terms.Hp;
    public override int MaxInitialHp => MinInitialHp;
    public override bool ShouldShowInCompendium => false;
    public override DamageSfxType TakeDamageSfxType => ModelDb.Monster<FakeMerchantMonster>().TakeDamageSfxType;
    public override string HurtSfx => ModelDb.Monster<FakeMerchantMonster>().HurtSfx;
    public override string DeathSfx => ModelDb.Monster<FakeMerchantMonster>().DeathSfx;

    // Base AssetPaths gathers this monster's own intents before it has a Creature.
    protected override string VisualsPath => MerchantVisuals.SkeletonPath;

    protected override MonsterMoveStateMachine GenerateMoveStateMachine()
    {
        var change = new MoveState("CHANGE_MOVE", GiveChange,
            new MultiAttackIntent(Terms.ChangeDamage, MerchantTerms.ChangeHits), new SaleDebuffIntent());
        var sale = new MoveState("SALE_MOVE", Sale, new SingleAttackIntent(Terms.SaleDamage));
        var restock = new MoveState("RESTOCK_MOVE", Restock, new DefendIntent(), new BuffIntent());
        change.FollowUpState = sale;
        sale.FollowUpState = restock;
        restock.FollowUpState = change;
        return new MonsterMoveStateMachine([change, sale, restock], change);
    }

    // Warn about the cost of playing extra cards. The offer itself also grants
    // resources, so it remains a player buff even though the tell is a debuff.
    internal sealed class SaleDebuffIntent() : DebuffIntent(false)
    {
        internal const string Prefix = "WANDERING_MERCHANT_SALE";
        protected override string IntentPrefix => Prefix;

        // The default animation key follows the localization prefix. Keep the
        // native debuff frames while using a merchant-specific hover title.
        public override string GetAnimation(IEnumerable<Creature> targets, Creature owner) => "debuff";
    }

    private void Say(string key) =>
        TalkCmd.Play(new LocString("monsters", Id.Entry + "." + key), Creature, VfxColor.Gold, VfxDuration.Short);

    private Task Sale(IReadOnlyList<Creature> targets)
    {
        if (Creature.HasPower<SaleStrengthPower>()) Say("sale");
        return DamageCmd.Attack(Terms.SaleDamage).FromMonster(this)
            .WithAttackerAnim("Attack", .15f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/the_kin_minion/the_kin_minion_quick_slash")
            .WithHitFx("vfx/vfx_attack_slash").Execute(null);
    }

    private async Task Restock(IReadOnlyList<Creature> targets)
    {
        Say("restock");
        await CreatureCmd.TriggerAnim(Creature, "Cast", .5f);
        await CreatureCmd.GainBlock(Creature, Terms.Block, ValueProp.Move, null);
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), Creature, 1, Creature, null);
    }

    private async Task GiveChange(IReadOnlyList<Creature> targets)
    {
        Say("change");
        await DamageCmd.Attack(Terms.ChangeDamage).FromMonster(this)
            .WithHitCount(MerchantTerms.ChangeHits).OnlyPlayAnimOnce()
            .WithAttackerAnim("spew", .15f).WithAttackerFx(null, "event:/sfx/ui/gold/gold_1")
            .WithHitFx("vfx/vfx_attack_slash").Execute(null);
        if (!Creature.IsAlive) return;
        foreach (var target in targets)
        {
            if (!target.IsPlayer || !target.IsAlive || target.HasPower<FirstThreeFreePower>()) continue;
            await PowerCmd.Apply<FirstThreeFreePower>(new ThrowingPlayerChoiceContext(),
                target, MerchantTerms.FreeCards, Creature, null);
        }
    }

    public override CreatureAnimator GenerateAnimator(MegaSprite sprite) => MerchantVisuals.Animate(sprite);

    public override void SetupSkins(MegaSprite sprite, MegaSkeleton skeleton) =>
        MerchantVisuals.HideStall(skeleton);
}
