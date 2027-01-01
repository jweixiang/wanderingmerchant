using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using WanderingMerchant;

internal static partial class Program
{
    // The game's private startup hook consumes UpFront RNG before GenerateRooms.
    // Bind it once through the runtime, including for large GPU map sweeps.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InitializeNewRun")]
    private static extern void InitializeNewRun(RunManager manager);

    private static void InitializeNativeRun(RunManager manager, RunState run)
    {
        InitializeNewRun(manager);
        Check(run.SharedRelicGrabBag.IsPopulated && run.Players[0].RelicGrabBag.IsPopulated,
            "Native startup did not populate both relic pools.");
        Check(run.ExtraFields.StartedWithNeow == run.UnlockState.IsEpochRevealed<NeowEpoch>(),
            "Native startup disagrees with Neow unlocks.");
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RollRoomTypeFor")]
    private static extern RoomType RollRoomTypeFor(RunManager manager, MapPointType type, IEnumerable<RoomType> banned);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateRoom")]
    private static extern AbstractRoom CreateRoom(RunManager manager, RoomType type, MapPointType point, AbstractModel? model);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "NabTheMap")]
    private static extern Task NabTheMap(TheLegendsWereTrue choice);

    private static void CheckNativeRuns()
    {
        var schedules = CreateRun("1").Acts.Select(act => act.GetRoomsDebug().ToSave()).ToArray();
        Check(schedules.Select(s => s.BossId?.ToString()).SequenceEqual([
            "ENCOUNTER.CEREMONIAL_BEAST_BOSS", "ENCOUNTER.KNOWLEDGE_DEMON_BOSS", "ENCOUNTER.AEONGLASS_BOSS"]),
            "Seed 1 A0: wrong bosses after new-run initialization.");
        Check(schedules[0].EventIds.Take(3).Select(id => id.ToString()).SequenceEqual([
            "EVENT.WAR_HISTORIAN_REPY", "EVENT.ROOM_FULL_OF_CHEESE", "EVENT.DOLL_ROOM"]),
            "Seed 1 A0: wrong act 1 event order after new-run initialization.");
        Check(CreateRun("1", 10).Players[0].Deck.Cards.OfType<AscendersBane>().Count() == 1,
            "Native A10 starting deck is missing its curse.");
        WithOfflineTestMode(() =>
        {
            MegaCrit.Sts2.Core.Modding.AssemblyInfo.Init();
            ModelIdSerializationCache.Init();
            CheckSpoilsEvent(false);
            CheckSpoilsEvent(true);
        });
        Console.WriteLine("Native startup: seed 1 bosses and event queue, A10 curse, seed 59 A0 TheLegendsWereTrue, " +
            "1 normal and 3 Hoarder cards, rejected duplicate, misplaced, missing and foreign markers");
    }

    private static void CheckSpoilsEvent(bool hoarder)
    {
        var run = CreateRun("59", 0, hoarder ? [ModelDb.Modifier<Hoarder>().ToMutable()] : []);
        var manager = RunManager.Instance;
        manager.GenerateMap().GetAwaiter().GetResult();
        var map = run.Map!;
        _ = Journey.GetDisplay();

        // The first item of the event queue is not necessarily the event in this question room.
        // Replay the room rolls and history without playing out the ancient or the combat.
        AbstractRoom? room = null;
        foreach (var point in new[] { map.StartingMapPoint, map.GetPoint(4, 1)!, map.GetPoint(5, 2)! })
        {
            if (run.CurrentMapPoint is { } from)
                Check(MapTravel.GetTravelablePointsFrom(run, from).Contains(point), "Seed 59 A0: invalid event path.");
            run.AddVisitedMapCoord(point.coord);
            var banned = RunManager.BuildRoomTypeBlacklist(run.CurrentMapPointHistoryEntry, point.Children);
            var type = RollRoomTypeFor(manager, point.PointType, banned);
            room = CreateRoom(manager, type, point.PointType, null);
            run.AppendToMapPointHistory(point.PointType, type, room.ModelId);
        }
        if (run.CurrentMapPoint?.PointType != MapPointType.Unknown ||
            room is not EventRoom { CanonicalEvent: TheLegendsWereTrue source } || !source.IsAllowed(run))
            throw new InvalidOperationException($"Seed 59 A0: expected TheLegendsWereTrue at (2,5), got {room?.ModelId}.");

        var player = run.Players.Single();
        var choice = (TheLegendsWereTrue)source.ToMutable();
        AccessTools.Property(typeof(EventModel), nameof(EventModel.Owner)).SetValue(choice, player);
        NabTheMap(choice).GetAwaiter().GetResult();

        var cards = player.Deck.Cards.OfType<SpoilsMap>().ToArray();
        Check(cards.Length == (hoarder ? 3 : 1), "Wrong number of Spoils Map cards from the event.");
        run.ClearVisitedMapCoordsDebug();
        run.CurrentActIndex = 1;
        manager.GenerateMap().GetAwaiter().GetResult();
        CheckSpoilsMap(run, cards[0]);
        CheckMap(run, Journey.PlanSeed(run), $"Seed 59 A0, Hoarder={hoarder}");
        CheckSpoilsMap(run, cards[0]);

        void RejectMarker(string error)
        {
            try { CheckSpoilsMap(run, cards[0]); }
            catch (InvalidOperationException e) when (e.Message == error) { return; }
            throw new InvalidOperationException($"Spoils Map checker missed an invalid marker. Expected {error}");
        }

        var chest = run.Map!.GetPoint(cards[0].SpoilsCoord!.Value)!;
        var monster = run.Map.GetAllMapPoints().First(p => p.PointType == MapPointType.Monster);
        var card = cards[^1];
        chest.AddQuest(card);
        RejectMarker("Duplicate or foreign Spoils Map marker.");
        chest.RemoveQuest(card);
        monster.AddQuest(card);
        RejectMarker("Spoils Map marker on the wrong room.");
        monster.RemoveQuest(card);
        chest.RemoveQuest(card);
        RejectMarker("Missing Spoils Map marker for a deck card.");
        var foreign = run.CreateCard<SpoilsMap>(player);
        chest.AddQuest(foreign);
        RejectMarker("Duplicate or foreign Spoils Map marker.");
        chest.RemoveQuest(foreign);
        chest.AddQuest(card);
        CheckSpoilsMap(run, cards[0]);
    }
}
