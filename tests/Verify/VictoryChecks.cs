using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using WanderingMerchant;

internal static partial class Program
{
    private static void CheckMerchantVictory() => WithOfflineTestMode(() =>
    {
        CheckMerchantVictory(0);
        CheckMerchantVictory(1);
        Console.WriteLine("Merchant victory: acts 1 and 2, native save, next floor, later acts, reroll, loss, vanilla encounter and fresh run");
    });

    private static void CheckMerchantVictory(int victoryAct)
    {
        var manager = RunManager.Instance;
        var run = CreateRun("1");
        run.CurrentActIndex = victoryAct;
        manager.GenerateMap().GetAwaiter().GetResult();
        var stop = Journey.GetDisplay()!.Stops[0];
        run.AddVisitedMapCoord(stop);
        run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
        var visit = RoundTrip(manager.ToSave(null));
        var combat = MerchantChallenge.CreateCombat(run);
        run.PushRoom(combat);
        var rooms = run.CurrentMapPointHistoryEntry!.Rooms;
        rooms.Add(new() { RoomType = RoomType.Monster, ModelId = combat.Encounter.Id });
        var started = RoundTrip(manager.ToSave(null));
        Check(Journey.GetDisplay()?.Met == stop, "Starting a challenge counted as a win");

        // Both EndCombatInternal and OnEnded(false) write the turn count.
        rooms[^1].TurnsTaken = 1;
        var loss = RoundTrip(manager.ToSave(null));
        combat.MarkPreFinished();
        Check(Journey.GetDisplay() == null, "Victory left the cached route visible before the save");
        var victory = RoundTrip(manager.ToSave(combat));
        Check(victory.PreFinishedRoom is { IsPreFinished: true }, "Missing native victory snapshot");

        RunState Load(SerializableRun save)
        {
            var restored = RunState.FromSerializable(RoundTrip(save));
            Set(manager, "<State>k__BackingField", restored);
            manager.SavedMapsToLoad = new() { [restored.CurrentActIndex] = save.Acts[restored.CurrentActIndex].SavedMap! };
            manager.GenerateMap().GetAwaiter().GetResult();
            if (save.PreFinishedRoom != null)
                restored.PushRoom(CombatRoom.FromSerializable(save.PreFinishedRoom, restored));
            return restored;
        }

        run = Load(victory);
        Check(run.CurrentRoom is CombatRoom { IsPreFinished: true } && Journey.GetDisplay() == null,
            "Reloading the victory before rewards restored a route");
        run.PopCurrentRoom();
        run.AddVisitedMapCoord(run.CurrentMapPoint!.Children.First().coord);
        // The next floor is saved before appending that floor's history.
        run = Load(manager.ToSave(null));
        Check(Journey.GetDisplay() == null, "Next-floor save lost the victory");
        run.AppendToMapPointHistory(MapPointType.Monster, RoomType.Monster, null);
        run = Load(manager.ToSave(null));
        Check(Journey.GetDisplay() == null, "Later floor history hid the victory");

        void CheckNoStops()
        {
            var planned = RoutePlanner.Create(run.Map!, Journey.PlanSeed(run)).Stops;
            Check(planned.Length > 0 && Journey.GetDisplay() == null, "Victory allowed a new route");
            run.AddVisitedMapCoord(planned[0]);
            var type = run.CurrentMapPoint!.PointType;
            Check(Journey.ResolveEntry(type, null) == type &&
                CreateRoom(manager, RoomType.Shop, MapPointType.Shop, null).GetType() == typeof(MerchantRoom),
                "A would-be stop replaced a room or converted an ordinary merchant after victory");
        }

        for (int act = victoryAct + 1; act < 3; act++)
        {
            run.CurrentActIndex = act;
            manager.GenerateMap().GetAwaiter().GetResult();
            run = Load(manager.ToSave(null));
            CheckNoStops();
            run.ClearVisitedMapCoordsDebug();
            run.Map = new GoldenPathActMap(run);
            CheckNoStops();
        }

        run = Load(loss);
        Check(Journey.GetDisplay()?.Met == stop, "A loss with recorded turns counted as victory");
        var other = RoundTrip(victory);
        var fake = ModelDb.GetId<FakeMerchantEventEncounter>();
        other.PreFinishedRoom!.EncounterId = fake;
        other.MapPointHistory[victoryAct][0].Rooms[^1].ModelId = fake;
        started.VisitedMapCoords.Add(run.CurrentMapPoint!.Children.First().coord);
        foreach (var save in new[] { visit, started, other })
        {
            run = Load(save);
            run.CurrentActIndex = victoryAct + 1;
            manager.GenerateMap().GetAwaiter().GetResult();
            Check(Journey.GetDisplay() is { Met: null, Stops.Length: > 0 },
                "A visit, unfinished fight or vanilla fake merchant suppressed the next act");
        }
        run = CreateRun("1");
        run.CurrentActIndex = victoryAct;
        manager.GenerateMap().GetAwaiter().GetResult();
        Check(Journey.GetDisplay()?.Stops.First() == stop, "Victory leaked into a new run with the same seed");
    }
}
