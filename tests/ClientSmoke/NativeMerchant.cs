using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Events.Custom;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.sts2.Core.Nodes.TopBar;

public static partial class MerchantQA
{
    private static async Task CheckNativeMerchants()
    {
        await StartRun("1", save: false);
        await CheckOpeningMap(TutorialCase.Skip, First);

        // Force the room rolls before the first wandering stop. Both throws
        // still go through the game's potion belt and target selector.
        async Task Enter(RoomType room, MapPointType point, EventModel? model = null)
        {
            var next = Run.CurrentMapPoint!.Children.OrderBy(p => p.coord.col).First().coord;
            SetFloor(Run, next.row + 1);
            await Manager.EnterMapCoordDebug(next, room, point, model);
            await Wait(1);
            Check(Run.CurrentMapCoord == next && Run.CurrentRoomCount == 1 && Modal == null,
                $"Entered native {room} at {next}");
        }

        await Enter(RoomType.Shop, MapPointType.Shop);
        var shop = NMerchantRoom.Instance ?? throw new Exception("Missing ordinary merchant view");
        Check(Run.CurrentRoom?.GetType() == typeof(MerchantRoom) && shop is not NBlitzMerchantRoom &&
              !Stock.IsBlitzShop && !shop.Inventory.IsOpen, "Ordinary shop with native inventory");
        int gold = Hero.Gold;
        var meter = Visible<NTopBarGold>().Single().GetNode<Label>("%GoldLabel");
        await ThrowAtNativeMerchant(shop.MerchantButton, "native-shop");
        await Until(() => Hero.Gold == gold + 100 && meter.Text == Hero.Gold.ToString(), "ordinary shop gold exchange");
        await Wait(.1); // Capture the settled top bar after its counting animation.
        Check(Run.CurrentRoomCount == 1 && Run.CurrentRoom is MerchantRoom && NMerchantRoom.Instance == shop &&
              !CombatManager.Instance.IsInProgress && shop.MerchantButton.IsEnabled && shop.ProceedButton.IsEnabled &&
              Run.CurrentMapPointHistoryEntry!.GetEntry(Hero.NetId).GoldGained == 100,
            $"Ordinary shop granted 100 gold ({gold} -> {Hero.Gold}) and stayed open for business");
        Snapshot("native-shop-gold");

        await Enter(RoomType.Event, MapPointType.Unknown, ModelDb.Event<FakeMerchant>());
        var room = (EventRoom)Run.CurrentRoom!;
        var fake = (FakeMerchant)room.LocalMutableEvent!;
        var view = (NFakeMerchant)fake.Node!;
        Check(!fake.StartedFight && !view.Inventory.IsOpen, "Native fake merchant before the throw");
        var rewards = fake.Inventory.RelicEntries.Where(e => e.IsStocked).Select(e => e.Model!.Id)
            .Prepend(ModelDb.Relic<FakeMerchantsRug>().Id).ToArray();
        gold = Hero.Gold;
        var coord = Run.CurrentMapCoord;
        await ThrowAtNativeMerchant(view.MerchantButton, "native-fake");
        await Until(ReadyForTurn, "fake merchant player turn", 30);
        var fight = (CombatRoom)Run.CurrentRoom!;
        var history = Run.CurrentMapPointHistoryEntry!;
        Check(fake.StartedFight && fight.Encounter is FakeMerchantEventEncounter &&
              fight.CombatState.HittableEnemies.Single().Monster is FakeMerchantMonster &&
              Run.CurrentMapCoord == coord && Run.CurrentRoomCount == 2 &&
              history.Rooms is [{ RoomType: RoomType.Event }, { RoomType: RoomType.Monster }] &&
              history.Rooms[1].ModelId == fight.Encounter.Id && history.GetEntry(Hero.NetId).GoldGained == 0 &&
              Hero.Gold == gold, $"Native fake merchant started {fight.Encounter.Id} on the event floor, gold unchanged ({gold})");
        var relics = fight.ExtraRewards[Hero].OfType<RelicReward>().Select(r => r.Relic!.Id);
        Check(rewards.Length > 1 && relics.SequenceEqual(rewards),
            $"Native fight retained the rug and {rewards.Length - 1} unsold relics");
        Snapshot("native-fake-combat");
    }

    private static async Task ThrowAtNativeMerchant(NMerchantButton button, string snapshot)
    {
        await PotionCmd.TryToProcure<FoulPotion>(Hero);
        var potion = Hero.Potions.OfType<FoulPotion>().Single();
        string raw = potion.DynamicDescription.GetRawText();
        string tip = potion.HoverTip.Description?.ReplaceLineEndings("\n") ?? "";
        const string warning = "投向游商会立即开战，不会获得金币。";
        Check(raw.Contains("{Damage}") && raw.Contains("{Gold}") &&
              tip.Split('\n') is [var damage, var exchange, warning] &&
              damage.Contains("12") && damage.Contains("伤害") &&
              exchange.Contains("换取") && exchange.Contains("100") && exchange.Contains("金币"),
            $"{snapshot} retained Foul Potion damage and gold variables and a single challenge warning: {tip}");
        var history = Run.CurrentMapPointHistoryEntry!.GetEntry(Hero.NetId);
        Check(potion.PassesCustomUsabilityCheck && FoulPotion.GetFoulPotionMerchantTarget(Run.CurrentRoom!).Item1 == button,
            $"{snapshot} is a valid Foul Potion target");
        await AimAtMerchant(potion);
        var at = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
        View.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at, Relative = Vector2.One }, true);
        await Wait(.3);
        Snapshot(snapshot + "-aim");
        await Click(button, .35);
        Snapshot(snapshot + "-reaction");
        await Until(() => !NTargetManager.Instance!.IsInSelection && !Hero.Potions.Contains(potion) &&
                          history.PotionUsed.Contains(potion.Id), $"{snapshot} potion use");
        Check(history.PotionUsed.Count == 1 && history.BlitzMerchantChoices.Count == 0,
            $"{snapshot} consumed one potion, recorded one use and no Blitz offers");
    }
}
