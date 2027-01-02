using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Saves;

public static partial class MerchantQA
{
    private static async Task CheckVictorySave(CombatRoom room)
    {
        // Read the native autosave before pressing Proceed or taking any loot.
        await Until(() => room.IsPreFinished && SaveManager.Instance.CurrentRunSaveTask == null, "victory save");
        var saved = SaveManager.Instance.LoadRunSave();
        Check(saved.Success && saved.SaveData is { PreFinishedRoom: { IsPreFinished: true } victory } run &&
              run.VisitedMapCoords.Last() == First && victory.EncounterId == room.Encounter.Id &&
              victory.EncounterState?.ContainsKey("shelf") == true &&
              run.MapPointHistory[0].Last().GetEntry(Hero.NetId).BlitzMerchantChoices.Count == 6,
            "Victory on disk before Proceed includes the finished encounter and six offers");
        File.Copy(SavePath, Path.Combine(Work, "evidence", "merchant-victory.save"));
    }

    private static void CheckClearedMap(string snapshot)
    {
        // The portrait, shop badges and dashed route all draw on this one layer.
        Check(Map.IsOpen && Visible<NMapPoint>().Any(p => p.Point == Run.Map!.StartingMapPoint) &&
              ReadDisplay() == null && OverlayCount() == 0,
            $"{snapshot}: act {Run.CurrentActIndex + 1} has a native map without merchant stops, portrait or dashed route");
        Snapshot(snapshot);
    }

    private static bool ReadyForTurn() => CombatManager.Instance.IsInProgress &&
        CombatManager.Instance.IsPartOfPlayerTurn(Hero) && !CombatManager.Instance.PlayerActionsDisabled &&
        Hero.PlayerCombatState?.Hand.Cards.Count > 0 && Visible<NEndTurnButton>().Any(b => b.IsEnabled) &&
        !Visible<NPlayerTurnBanner>().Any();

    private static async Task CheckLaterActs()
    {
        // Skip the unrelated fights and bosses. Use the game's actual act
        // transition, map replacement, map selection and save/load paths.
        async Task NextAct(int number)
        {
            await Until(ReadyForTurn, "normal combat ready before act change");
            await Manager.EnterNextAct();
            await Until(() => Map.IsOpen && Map.IsTravelEnabled, $"act {number} map");
            await Wait(5.5); // Allow the start-of-act map pan to finish.
            Check(Run.CurrentActIndex == number - 1 && Run.CurrentRoom is MapRoom,
                $"Entered act {number} through RunManager");
            CheckClearedMap($"merchant-act-{number}");
        }

        await NextAct(2);
        var original = Run.Map!;
        await Travel(original.StartingMapPoint.coord);
        await RelicCmd.Obtain<GoldenCompass>(Hero);
        Check(Run.Map is GoldenPathActMap && !ReferenceEquals(Run.Map, original),
            "Golden Compass replaced the second-act map");

        // Seed 1 normally puts the sole Golden Path stall on this monster.
        var stop = new MapCoord(3, 5);
        SimulateFloors([3, 3, 3, 3]);
        Map.SetTravelEnabled(true);
        Map.Open(true);
        RecalculateTravelability(Map);
        await Wait(1.2);
        CheckClearedMap("merchant-act-2-compass");
        await Travel(stop);
        bool OriginalRoom() => Run.CurrentActIndex == 1 && Hero.GetRelic<GoldenCompass>()?.GoldenPathAct == 1 &&
            Run.CurrentMapPoint?.PointType == MapPointType.Monster &&
            Run.CurrentMapPointHistoryEntry?.MapPointType == MapPointType.Monster &&
            Run.CurrentRoom is CombatRoom && NMerchantRoom.Instance == null;
        Check(OriginalRoom(), $"The would-be merchant stop {stop} opened its original combat");
        await Reload(stop, "merchant-act-2-compass");
        Check(OriginalRoom(), $"The saved Golden Path still opened the original combat at {stop}");
        if (Dread)
        {
            // Seed 1's second-act Dominion requires a status choice before drawing.
            await Until(() => Visible<NChooseACardSelectionScreen>().Any() &&
                Visible<NGridCardHolder>().Any(c => c.CardModel is Sloth && c.Hitbox.IsEnabled), "Dominion choice");
            // SelectHolder ignores the first 350 ms while the cards fan out.
            await Wait(.6);
            await Click(Visible<NGridCardHolder>().Single(c => c.CardModel is Sloth).Hitbox);
            await Until(() => !Visible<NChooseACardSelectionScreen>().Any(), "resolved Dominion choice");
        }
        await Until(ReadyForTurn, "normal combat after Golden Path reload");
        Map.Open(false);
        await Wait(.7);
        CheckClearedMap("merchant-act-2-reloaded");
        Map.Close(false);
        await NextAct(3);
    }

    private static async Task CheckNewRunAndLoss()
    {
        await StartRun("1", save: true);
        // Put the potion on the belt before the game autosaves the shop entry.
        await PotionCmd.TryToProcure<FoulPotion>(Hero);
        await Approach("1", Dread ? [2, 2, 3] : [5, 6, 5], [First, Dread ? new(2, 12) : new(1, 10)],
            "merchant-new-run-map");
        await Travel(First);
        var original = Dread ? MapPointType.Monster : MapPointType.Unknown;
        CheckRoom(First, original);
        Snapshot("merchant-new-run-shop");
        var deck = ChallengeDeck();
        var shelf = Shelf();
        int gold = Hero.Gold, hp = Hero.Creature.CurrentHp;
        await OpenShelf();
        await BuyRemoval(gold, Hero.ExtraFields.CardShopRemovalsUsed);
        await CloseShelf();
        await ThrowAtMerchant(Hero.Potions.OfType<FoulPotion>().Single(), "merchant-interrupted");
        await Until(ReadyForTurn, "interrupted fight ready");
        void EndTurn() => Manager.ActionQueueSynchronizer.RequestEnqueue(
            new EndPlayerTurnAction(Hero, Hero.PlayerCombatState!.TurnNumber));
        EndTurn();
        await Until(() => Hero.Creature.CurrentHp < hp && ReadyForTurn(), "interrupted fight second turn");
        Check(StockRetired(First), "Starting the fight did not retire the merchant for the run");
        Snapshot("merchant-interrupted");
        await Reload(First, "merchant-interrupted");
        CheckRoom(First, original);
        Check(Hero.Potions.Single() is FoulPotion && Hero.Gold == gold && Hero.Creature.CurrentHp == hp &&
              ChallengeDeck() == deck && Shelf() == shelf && Run.CurrentMapPointHistoryEntry is { } entry &&
              entry.Rooms is [{ RoomType: RoomType.Shop }] && entry.GetEntry(Hero.NetId).PotionUsed.Count == 0,
            "Interrupted fight restored shop entry, potion, HP, deck, six offers and no recorded throw");
        await OpenShelf();
        Snapshot("merchant-interrupted-reloaded");
        await CloseShelf();

        var fight = await ThrowAtMerchant(Hero.Potions.OfType<FoulPotion>().Single(), "merchant-loss");
        await Until(ReadyForTurn, "loss fight ready");
        Hero.Creature.SetCurrentHpInternal(1);
        EndTurn();
        await Until(() => Manager.HasRunEnded && Visible<NGameOverScreen>().Any(), "game over after merchant attack", 30);
        await Wait(2);
        Check(Hero.Creature.IsDead && !fight.IsPreFinished && StockRetired(First) && !SaveManager.Instance.HasRunSave &&
              Manager.History is { Win: false, WasAbandoned: false } loss && loss.KilledByEncounter == fight.Encounter.Id &&
              !Visible<NRewardsScreen>().Any() && NMerchantRoom.Instance == null &&
              Hero.Gold == gold && ChallengeDeck() == deck && !Hero.Potions.Any() &&
              loss.MapPointHistory[0].Last().GetEntry(Hero.NetId).BlitzMerchantChoices is { Count: 6 } choices &&
              choices.All(c => !c.wasPicked),
            "Merchant killed the player: recorded a loss, cleared the save, no rewards or loot table");
        Snapshot("merchant-loss");
    }
}
