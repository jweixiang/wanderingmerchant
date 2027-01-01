using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.sts2.Core.Nodes.TopBar;

// Temporary companion mod. The release DLL is discovered and loaded by the game.
[ModInitializer(nameof(Initialize))]
public static class MerchantQA
{
    private static SceneTree Tree => (SceneTree)Engine.GetMainLoop();
    private static Window View => Tree.Root;
    private static NGame Game => NGame.Instance!;
    private static RunManager Manager => RunManager.Instance;
    private static RunState Run => Manager.DebugOnlyGetState() ?? throw new Exception("No active run");
    private static Player Hero => Run.Players.Single();
    private static NMapScreen Map => NMapScreen.Instance!;
    private static NBlitzMerchantRoom Shop => (NBlitzMerchantRoom)NMerchantRoom.Instance!;
    private static MerchantInventory Stock => Manager.MerchantSynchronizer.GetLocalInventory();
    private static string Work => Directory.GetParent(Path.GetDirectoryName(OS.GetExecutablePath())!)!.FullName;
    private static readonly MapCoord First = new(4, 4);
    private static readonly MapCoord Next = new(4, 5);

    public static void Initialize()
    {
        // Never drive a normal client, even if the QA DLL is installed by mistake.
        var dir = Path.GetFileName(Work);
        if (!dir.StartsWith("client-smoke-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(dir["client-smoke-".Length..], "N", out var id) ||
            Path.GetFileName(OS.GetUserDataDir()) != $"WMClientSmoke-{id:N}" ||
            !OS.GetCmdlineArgs().Contains("--force-steam=off")) return;
        Callable.From(() => { _ = Verify(); }).CallDeferred();
    }

    private static async Task Verify()
    {
        try
        {
            await Game.GameStartupComplete;
            // Startup completes while Common assets can still be loading. Give
            // the menu time to enqueue them, then wait for the loader to drain.
            await Wait(1);
            await Until(() => NAssetLoader.Instance is { } loader && !loader.IsProcessing(),
                "startup asset loading", timeoutSeconds: 60);
            Log("Startup asset loader idle");
            Check(!TestMode.IsOn && Game.MainMenu != null && !SaveManager.Instance.HasRunSave,
                $"Fresh client, TestMode off, display={DisplayServer.GetName()}");
            await CheckMonster();
            await CheckRemoval();
            await Game.ReturnToMainMenu();
            Log("PASS");
            Tree.Quit();
        }
        catch (Exception error)
        {
            Log($"FAIL {error}");
            try { Snapshot("failure"); } catch (Exception e) { Log(e.Message); }
            Tree.Quit(2);
        }
    }

    private static async Task CheckMonster()
    {
        var stop = new MapCoord(1, 4);
        await Approach("12", [0, 0, 0], [stop, new(3, 7), new(2, 11)], save: false);
        await Travel(stop);
        CheckRoom(stop, MapPointType.Monster);
        Snapshot("12-monster");
        await Proceed(stop);
        Check(Hero.Deck.Cards.Count == 10 && Stock.BlitzChoicesRemaining == 3,
            "Seed 12 proceeded without opening the shelf");
        await Game.ReturnToMainMenu();
        await Wait(1);
    }

    private static async Task CheckRemoval()
    {
        await Approach("1", [5, 6, 5], [First, new(1, 10)], save: true);
        await Travel(First);
        CheckRoom(First, MapPointType.Unknown);
        Snapshot("1-room");
        var shelf = Shelf();
        int gold = Hero.Gold, used = Hero.ExtraFields.CardShopRemovalsUsed;
        await OpenShelf();
        Snapshot("1-stock");
        await OpenRemoval();
        await Click(Visible<NBackButton>().Single(b => b.Name == "Close" && b.IsEnabled));
        await Until(() => !Visible<NDeckCardSelectScreen>().Any(), "return from cancel");
        Check(Shop.Inventory.IsOpen && Stock.BlitzChoicesRemaining == 3 && Shelf() == shelf &&
              Hero.Deck.Cards.Count == 10 && Hero.Gold == gold, "Cancel left three choices and ten cards");
        await BuyRemoval(gold, used);
        var bought = Shelf();
        await CloseShelf();
        await OpenShelf();
        Check(Shelf() == bought && Stock.BlitzChoicesRemaining == 2 && Hero.Deck.Cards.Count == 9,
            "Reopened shelf retained the used item and two choices");
        Snapshot("1-reopened");
        await CloseShelf();

        await Reload(First);
        CheckRoom(First, MapPointType.Unknown);
        Check(Hero.Deck.Cards.Count == 10 && Hero.Gold == gold && Shelf() == shelf,
            "Entry save restored ten cards, three choices and the same stock");
        await OpenShelf();
        Snapshot("1-reloaded");
        await BuyRemoval(gold, used);
        await CloseShelf();
        await Proceed(First);
        Snapshot("1-after");
        await Travel(Next);
        Check(Run.CurrentRoom is CombatRoom && Hero.Deck.Cards.Count == 9,
            "Next floor opened a normal combat with nine cards");
        await Reload(Next);
        Check(Run.CurrentRoom is CombatRoom && Hero.Deck.Cards.Count == 9 && Hero.Gold == gold &&
              Hero.ExtraFields.CardShopRemovalsUsed == used && StockRetired(First),
            "Next-floor reload retained removal and retired the other stop");
        Snapshot("1-next-reloaded");
    }

    private static async Task Approach(string seed, int[] cols, MapCoord[] expected, bool save)
    {
        var rng = new Rng(StringHelper.GetDeterministicHashCode(seed), "act_selection");
        var acts = ActModel.GetRandomList(rng, UnlockState.all, false).ToList();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var run = await Game.StartNewSingleplayerRun(player, save, acts, [], seed, GameMode.Standard, false, 0);
        await Wait(1);
        // Only the intermediate rooms are simulated. Keep native history and voting in sync.
        for (int i = 0; i < cols.Length; i++)
        {
            var point = run.Map!.GetPoint(cols[i], i + 1)!;
            if (!run.CurrentMapPoint!.Children.Contains(point) || !run.AddVisitedMapCoord(point.coord))
                throw new Exception($"Invalid trail to {point.coord}");
            SetFloor(run, i + 2);
            var banned = RunManager.BuildRoomTypeBlacklist(run.CurrentMapPointHistoryEntry, point.Children);
            var type = RollRoomTypeFor(Manager, point.PointType, banned);
            var room = CreateRoom(Manager, type, point.PointType, null);
            run.AppendToMapPointHistory(point.PointType, type, room.ModelId);
        }
        AfterMapLocationChanged(Manager);
        Map.SetTravelEnabled(true);
        Map.Open(true);
        RecalculateTravelability(Map);
        await Wait(1.2);
        var (stops, met) = Display();
        Check(stops.SequenceEqual(expected) && met == null && HasOverlay(),
            $"Seed {seed} after three simulated floors, route {string.Join(" ", stops)}");
        Snapshot(seed + "-map");
    }

    private static async Task Travel(MapCoord target)
    {
        var point = Visible<NMapPoint>().Single(p => p.Point.coord == target);
        Check(Map.IsOpen && point.IsEnabled && point.State == MapPointState.Travelable,
            $"Selected a reachable node {target}");
        await Click(point);
        await Until(() => Run.CurrentMapCoord == target && Run.CurrentRoomCount == 1 &&
                          !Map.IsTraveling && !Map.IsOpen, $"arrival at {target}");
        await Wait(.8);
    }

    private static void CheckRoom(MapCoord at, MapPointType original)
    {
        Check(Run.GameMode == GameMode.Standard && Run.CurrentMapPoint?.PointType == original &&
              Run.CurrentMapCoord == at && Run.CurrentRoom is MerchantRoom && Run.CurrentRoomCount == 1 &&
              Run.CurrentMapPointHistoryEntry?.MapPointType == MapPointType.Shop && StockRetired(at) &&
              TopBar(Visible<NTopBarRoomIcon>().Single()) == MapPointType.Shop,
            $"{original} {at} became a single shop, map preserved and later stops retired");
        Check(Shop.IsVisibleInTree() && Shop.ProceedButton.IsEnabled && !Shop.Inventory.IsOpen &&
              Stock is { IsBlitzShop: true, BlitzEntries.Count: 6, BlitzChoicesRemaining: 3 } &&
              Stock.BlitzEntries.All(e => e.Cost == 0) && Stock.BlitzEntries.Take(5).All(e => !e.IsCursed) &&
              Stock.BlitzEntries[^1].IsCursed, "Shelf closed, proceed enabled, five regular items plus one cursed");
    }

    private static string Shelf() => string.Join(",", Stock.BlitzEntries.Select(e =>
        $"{e.MerchantEntryType}/{e.GenerateHistoryEntry(false).modelId}/{e.Status}"));

    private static async Task OpenShelf()
    {
        await Click(Shop.MerchantButton);
        Check(Shop.Inventory.IsOpen && !Shop.ProceedButton.IsEnabled && Visible<NBlitzMerchantSlot>().Count() == 6,
            $"Opened six slots with {Stock.BlitzChoicesRemaining} choices");
    }

    private static async Task CloseShelf()
    {
        await Click(Visible<NBackButton>().Single(b => b.Name == "BackButton" && b.IsEnabled));
        Check(!Shop.Inventory.IsOpen && Shop.ProceedButton.IsEnabled, "Closed shelf and returned to room");
    }

    private static async Task OpenRemoval()
    {
        var slot = Visible<NBlitzMerchantSlot>().Single(s => s.Entry is BlitzMerchantCardRemovalEntry);
        await Click(slot.Hitbox);
        await Until(() => Visible<NDeckCardSelectScreen>().Any(), "card removal selection");
    }

    private static async Task BuyRemoval(int gold, int used)
    {
        await OpenRemoval();
        var card = Visible<NGridCardHolder>().First(c => c.CardModel?.Id.ToString() == "CARD.STRIKE_IRONCLAD");
        await Click(card.Hitbox);
        await Click(Visible<NConfirmButton>().Single(b => b.Name == "PreviewConfirm" && b.IsEnabled));
        await Until(() => Stock.BlitzChoicesRemaining == 2 && !Visible<NDeckCardSelectScreen>().Any(), "settled removal");
        await Wait(1.6);
        Check(Hero.Deck.Cards.Count == 9 && Hero.Gold == gold && Hero.ExtraFields.CardShopRemovalsUsed == used &&
              !Stock.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single().IsStocked,
            $"Removed one card, choices=2, gold={gold}, paid removals={used}");
    }

    private static async Task Proceed(MapCoord at)
    {
        await Click(Shop.ProceedButton);
        Check(Map.IsOpen && HasOverlay() && StockRetired(at), "Proceed opened map with only the visited stop");
    }

    private static async Task Reload(MapCoord at)
    {
        if (SaveManager.Instance.CurrentRunSaveTask is { } saving) await saving;
        var path = Path.Combine(Work, "profile/default/1/modded/profile1/saves/current_run.save");
        var old = Run;
        Check(SaveManager.Instance.HasRunSave && new FileInfo(path).Length > 0, $"Disk save exists at floor {at.row}");
        await Game.ReturnToMainMenu();
        await Wait(1);
        await Continue(Game.MainMenu!);
        await Wait(1);
        Check(!ReferenceEquals(old, Run) && Run.CurrentMapCoord == at && Run.Map is SavedActMap,
            $"Main menu continued a saved map at {at}");
    }

    private static bool HasOverlay() =>
        Map.GetNode("TheMap/Points").GetChildren().Count(n => n.Name == "WanderingMerchantRoute") == 1;

    private static bool StockRetired(MapCoord at)
    {
        var (stops, met) = Display();
        return met == at && stops is [var only] && only == at;
    }

    // Read the release assembly's internal display without rebuilding or replacing it.
    private static (MapCoord[] Stops, MapCoord? Met) Display()
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "WanderingMerchant");
        var display = assembly.GetType("WanderingMerchant.Journey", true)!
            .GetMethod("GetDisplay", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)
            ?? throw new Exception("No merchant display");
        var type = display.GetType();
        return ((MapCoord[])type.GetProperty("Stops")!.GetValue(display)!,
            (MapCoord?)type.GetProperty("Met")!.GetValue(display));
    }

    private static IEnumerable<T> Visible<T>() where T : Control =>
        View.FindChildren("*", recursive: true, owned: false).OfType<T>().Where(c => c.IsVisibleInTree());

    // Push events to this viewport only. The desktop pointer never moves.
    private static async Task Click(Control target)
    {
        var at = target.GetGlobalTransformWithCanvas() * (target.Size * .5f);
        View.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at, Relative = Vector2.One }, true);
        await Wait(.15);
        var hit = View.GuiGetHoveredControl();
        if (hit == null || (hit != target && !target.IsAncestorOf(hit)))
            throw new Exception($"Expected {target.GetPath()} at {at}, hit {hit?.GetPath()}");
        Log($"Click {target.GetType().Name} {target.Name} at {at}");
        foreach (bool down in new[] { true, false })
            View.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = at,
                GlobalPosition = at, Pressed = down, ButtonMask = down ? MouseButtonMask.Left : 0 }, true);
        await Wait(1);
    }

    private static void Snapshot(string name)
    {
        if (DisplayServer.GetName() == "headless") return;
        using var image = View.GetTexture().GetImage();
        if (image.SavePng(Path.Combine(Work, "evidence", name + ".png")) != Error.Ok)
            throw new IOException("Could not save screenshot " + name);
    }

    private static async Task Until(Func<bool> ready, string label, int timeoutSeconds = 15)
    {
        for (int i = 0; i < timeoutSeconds * 10; ++i)
        {
            if (ready()) return;
            await Wait(.1);
        }
        throw new TimeoutException(label);
    }

    private static async Task Wait(double seconds) =>
        await Tree.ToSignal(Tree.CreateTimer(seconds, true, false, true), SceneTreeTimer.SignalName.Timeout);

    private static void Log(string text) => GD.Print("[QA] " + text);
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        Log("OK " + label);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ActFloor")]
    private static extern void SetFloor(RunState run, int value);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AfterMapLocationChanged")]
    private static extern void AfterMapLocationChanged(RunManager manager);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RollRoomTypeFor")]
    private static extern RoomType RollRoomTypeFor(RunManager manager, MapPointType type, IEnumerable<RoomType> banned);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateRoom")]
    private static extern AbstractRoom CreateRoom(RunManager manager, RoomType type, MapPointType point, AbstractModel? model);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RecalculateTravelability")]
    private static extern void RecalculateTravelability(NMapScreen screen);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetCurrentMapPointType")]
    private static extern MapPointType TopBar(NTopBarRoomIcon icon);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnContinueButtonPressedAsync")]
    private static extern Task Continue(NMainMenu menu);
}
