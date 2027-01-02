using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace WanderingMerchant;

internal sealed record MerchantShelf(string Seed, StockState Stock);

// ModelDb discovers combat models in the mod assembly. Their type names
// also determine the IDs stored in combat saves and map history.
internal sealed class WanderingMerchantEncounter : EncounterModel
{
    // The victory save contains only the combat room, without its parent shop.
    // Keep the actual variants and picks, including empty enchantment rolls.
    internal MerchantShelf? Shelf { get; set; }

    public override Dictionary<string, string> SaveCustomState() =>
        Shelf == null ? [] : new() { ["shelf"] = JsonSerializer.Serialize(Shelf) };

    public override void LoadCustomState(Dictionary<string, string> state)
    {
        if (state.TryGetValue("shelf", out var json))
            Shelf = JsonSerializer.Deserialize<MerchantShelf>(json);
    }

    public override RoomType RoomType => RoomType.Monster;
    // Older preview saves without a shelf retain their original reward.
    public override int MinGoldReward => 300;
    public override int MaxGoldReward => MinGoldReward;
    public override IEnumerable<MonsterModel> AllPossibleMonsters => [ModelDb.Monster<WanderingMerchantMonster>()];

    // Use the current act's background and standard single-enemy placement.
    protected override IReadOnlyList<(MonsterModel, string?)> GenerateMonsters() =>
        [(WanderingMerchantMonster.CreateForRun(RunManager.Instance.DebugOnlyGetState()), null)];
}

// The game also looks up the encounter by ID outside combat, including after
// loading a save. Install the entries before the locale change is broadcast.
[HarmonyPatch(typeof(LocManager), "SetLanguageInternal")]
internal static class MerchantCombatText
{
    private static void Prefix(string language, Dictionary<string, LocTable> tables)
    {
        bool chinese = language is "zhs" or "zht";
        string name = chinese ? "游商" : "Wandering Merchant";
        var potions = tables["potions"];
        string key = ModelDb.GetId<FoulPotion>().Entry + ".description";
        string description = potions.GetRawText(key);
        string warning = chinese
            ? "投向游商会立即开战，不会获得金币。"
            : "Throwing it at the Wandering Merchant immediately starts a fight and grants no Gold.";
        // Reusing a locale's tables must not append the warning a second time.
        if (!description.Contains(warning, StringComparison.Ordinal))
            potions.MergeWith(new() { [key] = description + "\n" + warning });

        string encounter = ModelDb.GetId<WanderingMerchantEncounter>().Entry;
        string monster = ModelDb.GetId<WanderingMerchantMonster>().Entry;
        var encounters = tables["encounters"];
        encounters.MergeWith(new()
        {
            [encounter + ".title"] = name,
            [encounter + ".loss"] = encounters.GetRawText(ModelDb.GetId<FakeMerchantEventEncounter>().Entry + ".loss")
        });
        tables["monsters"].MergeWith(new()
        {
            [monster + ".name"] = name,
            [monster + ".sale"] = chinese ? "说好了，只送三件！" : "I said the first THREE were free!",
            [monster + ".restock"] = chinese ? "等我补个货。" : "Let me restock.",
            [monster + ".change"] = chinese ? "拿好你的零钱！" : "Keep the change!"
        });
        string power = ModelDb.GetId<FirstThreeFreePower>().Entry;
        tables["intents"].MergeWith(new()
        {
            [WanderingMerchantMonster.SaleDebuffIntent.Prefix + ".title"] = chinese ? "弱化" : "Debuff",
            [WanderingMerchantMonster.SaleDebuffIntent.Prefix + ".description"] = chinese
                ? "攻击后给予你[gold]前三件免费[/gold]。\n下回合，从第4张牌起，每张牌都让游商获得[gold]临时力量[/gold]。"
                : "After attacking, the merchant gives you [gold]First Three Free[/gold]. Next turn, he gains temporary [gold]Strength[/gold] for each card you play after the third."
        });
        tables["powers"].MergeWith(new()
        {
            [power + ".title"] = chinese ? "前三件免费" : "First Three Free",
            [power + ".description"] = chinese
                ? "促销开始时，你额外获得[blue]{Energy}[/blue]点能量，多抽[blue]{Draw}[/blue]张牌。\n从你打出的第[blue]{Start}[/blue]张牌起，每打出一张牌，游商便获得[blue]{Step}[/blue]点临时力量，最多获得[blue]{Cap}[/blue]点，持续至游商回合结束。"
                : "When the sale starts, gain [blue]{Energy}[/blue] extra Energy and draw [blue]{Draw}[/blue] extra cards.\nStarting with card [blue]{Start}[/blue], each card you play grants the merchant [blue]{Step}[/blue] temporary Strength, up to [blue]{Cap}[/blue]. This lasts until the end of his turn."
        });
    }
}
