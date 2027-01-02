using MegaCrit.Sts2.Core.Entities.Ascension;

namespace WanderingMerchant;

// Snapshot the offer when the encounter creates its merchant. The game asks
// for HP before the monster has a Creature or a combat state.
internal readonly record struct MerchantTerms(int Hp, int SaleDamage, int Surcharge,
    int Block, int ChangeDamage, int Energy, int Draw)
{
    internal const int FreeCards = 3;
    internal const int MaxCharges = 3;
    internal const int ChangeHits = 3;

    internal static MerchantTerms For(int actIndex, int ascension)
    {
        int act = Math.Clamp(actIndex, 0, 2);
        bool tough = ascension >= (int)AscensionLevel.ToughEnemies;
        int deadly = ascension >= (int)AscensionLevel.DeadlyEnemies ? 1 : 0;
        int hp = act switch { 0 => 96, 1 => 145, _ => 230 };
        return new MerchantTerms(
            Hp: hp + (tough ? 10 + 5 * act : 0),
            SaleDamage: 10 + 4 * act + 2 * deadly,
            // An unmodified 5-Block Defend should still help after the third play.
            Surcharge: act == 0 && deadly == 0 ? 3 : 4,
            Block: 6 + 4 * act,
            ChangeDamage: 4 + 2 * act + deadly,
            Energy: act == 2 ? 2 : 1,
            Draw: act == 0 ? 2 : 3);
    }
}
