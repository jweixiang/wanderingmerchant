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
using MegaCrit.Sts2.Core.Nodes.Ftue;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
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
public static partial class MerchantQA
{
    private enum TutorialCase { Accept, Skip, Resume, OpenShop, Challenge, NativeMerchant, Gamepad, LaterActs, Starter, CombatExtras }

    private static SceneTree Tree => (SceneTree)Engine.GetMainLoop();
    private static Window View => Tree.Root;
    private static NGame Game => NGame.Instance!;
    private static RunManager Manager => RunManager.Instance;
    private static RunState Run => Manager.DebugOnlyGetState() ?? throw new Exception("No active run");
    private static Player Hero => Run.Players.Single();
    private static NMapScreen Map => NMapScreen.Instance!;
    private static Control? Modal => NModalContainer.Instance?.OpenModal as Control;
    private static NBlitzMerchantRoom Shop => (NBlitzMerchantRoom)NMerchantRoom.Instance!;
    private static MerchantInventory Stock => Manager.MerchantSynchronizer.GetLocalInventory();
    private static string Work => Directory.GetParent(Path.GetDirectoryName(OS.GetExecutablePath())!)!.FullName;
    private static readonly bool Dread = System.Environment.GetEnvironmentVariable("WM_GAME_MODE") == "Dread";
    private static GameMode Mode => Dread ? GameMode.Dread : GameMode.Standard;
    private static int Ascension => Dread ? 10 : 0;
    private static int StartingCards => Dread ? 11 : 10; // A10 includes Ascender's Bane.
    private static readonly MapCoord[] Seed12Stops = [new(1, 4), new(3, 7), Dread ? new(1, 10) : new(2, 11)];
    private static readonly MapCoord First = Dread ? new(3, 4) : new(4, 4);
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
            var tutorial = System.Environment.GetEnvironmentVariable("WM_TUTORIAL_CASE") switch
            {
                null or "" or "accept" => TutorialCase.Accept,
                "skip" => TutorialCase.Skip,
                "resume" => TutorialCase.Resume,
                "merchant" => TutorialCase.OpenShop,
                "challenge" => TutorialCase.Challenge,
                "nativemerchant" => TutorialCase.NativeMerchant,
                "gamepad" => TutorialCase.Gamepad,
                "lateracts" => TutorialCase.LaterActs,
                "starter" => TutorialCase.Starter,
                "combatextras" => TutorialCase.CombatExtras,
                var value => throw new ArgumentException($"Unknown WM_TUTORIAL_CASE: {value}")
            };
            Check(!TestMode.IsOn && Game.MainMenu != null &&
                  (tutorial == TutorialCase.Resume || !SaveManager.Instance.HasRunSave),
                $"Isolated client, TestMode off, display={DisplayServer.GetName()}, tutorial={tutorial}");
            if (tutorial == TutorialCase.NativeMerchant) await CheckNativeMerchants();
            else if (tutorial == TutorialCase.Gamepad) await CheckGamepad();
            else if (tutorial == TutorialCase.LaterActs) await CheckLaterActFights();
            else if (tutorial == TutorialCase.Starter) await CheckStarterFight();
            else if (tutorial == TutorialCase.CombatExtras) await CheckCombatExtras();
            else if (tutorial == TutorialCase.Challenge) await CheckChallenge();
            else await CheckMonster(tutorial);
            if (tutorial == TutorialCase.Accept)
            {
                // Take the other branch to see the portrait beside the missed first stall.
                await StartRun("12", save: false);
                await Approach("12", [4, 4, 3, Dread ? 2 : 4], Seed12Stops, "12-missed");
                await Game.ReturnToMainMenu();
                await Wait(1);
                await CheckRemoval();
                await Game.ReturnToMainMenu();
            }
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

    private static async Task CheckMonster(TutorialCase tutorial)
    {
        var stop = Seed12Stops[0];
        await StartRun("12", save: false);
        var nativeShopSeen = SaveManager.Instance.Progress.FtueCompleted.Contains("merchant_ftue");
        await CheckOpeningMap(tutorial, stop);
        await Approach("12", [0, 0, 0], Seed12Stops);
        await Travel(stop);
        if (tutorial == TutorialCase.Accept)
            await ClickModal("WanderingMerchantShopTip", "FtueConfirmButton", "tutorial-shop");
        if (tutorial == TutorialCase.OpenShop)
        {
            await ClickModal("WanderingMerchantShopTip", "SneakyHitbox", "tutorial-shop");
            Check(Shop.Inventory.IsOpen && Stock.BlitzChoicesRemaining == 3, "Clicking the highlighted merchant opened the shelf");
            await CloseShelf();
        }
        Check(SaveManager.Instance.Progress.FtueCompleted.Contains("merchant_ftue") == nativeShopSeen,
            "Native shop tutorial progress unchanged");
        CheckRoom(stop, MapPointType.Monster);
        Snapshot("12-monster");
        await Proceed(stop);
        Check(Hero.Deck.Cards.Count == StartingCards && Stock.BlitzChoicesRemaining == 3,
            "Seed 12 proceeded without spending a pick");
        await Game.ReturnToMainMenu();
        await Wait(1);
    }

    private static async Task CheckOpeningMap(TutorialCase tutorial, MapCoord stop)
    {
        // Exercise the actual opening animation and native prompt before simulating floors.
        if (tutorial == TutorialCase.Skip) SaveManager.Instance.SetFtuesEnabled(false);
        bool nativeEnabled = SaveManager.Instance.Progress.EnableFtues;
        bool nativePrompt = !SaveManager.Instance.SeenFtue(NMapSelectFtue.id);
        Map.SetTravelEnabled(true);
        Map.Open(false);
        if (nativePrompt)
        {
            await Until(() => Modal is NMapSelectFtue, "native map tutorial");
            await ClickModal(Modal!.Name, "FtueConfirmButton");
        }
        else
        {
            await Wait(5.5); // Opening pan and the delayed native tutorial check.
        }

        if (tutorial != TutorialCase.Resume)
        {
            bool accept = tutorial != TutorialCase.Skip;
            await ClickModal("WanderingMerchantWelcome", accept ? "YesButton" : "NoButton", "tutorial-welcome");
            if (accept)
            {
                Check(HasOverlay() && Visible<NMapPoint>().Any(p => p.Point.coord == stop && Map.IsNodeOnScreen(p)),
                    $"Opening map shows the route and the first stop {stop}");
                await ClickModal("WanderingMerchantMapTip", "FtueConfirmButton", "tutorial-map");
            }
        }
        Check(Map.IsOpen && Map.IsTravelEnabled && Modal == null, $"Opening map available after {tutorial}");
        Check(SaveManager.Instance.Progress.EnableFtues == nativeEnabled, "Vanilla tutorial preference unchanged");
        Snapshot("12-opening-map");
        Map.Close(false);
    }

    private static async Task ClickModal(string name, string button, string? snapshot = null)
    {
        await Until(() => Modal?.Name == name, name);
        await Wait(1); // Capture the settled modal before hover or click animations.
        if (Modal is not { } modal || modal.Name != name ||
            modal.FindChild(button, recursive: true, owned: false) is not NClickableControl { IsEnabled: true } target ||
            !target.IsVisibleInTree())
            throw new InvalidOperationException($"Expected visible {name}/{button}, got {Modal?.Name}");
        if (snapshot != null) Snapshot(snapshot);
        await Click(target);
    }

    private static async Task CheckRemoval()
    {
        await StartRun("1", save: true);
        var original = Dread ? MapPointType.Monster : MapPointType.Unknown;
        await Approach("1", Dread ? [2, 2, 3] : [5, 6, 5], [First, Dread ? new(2, 12) : new(1, 10)]);
        await Travel(First);
        CheckRoom(First, original);
        Snapshot("1-room");
        var shelf = Shelf();
        int gold = Hero.Gold, used = Hero.ExtraFields.CardShopRemovalsUsed;
        await OpenShelf();
        Snapshot("1-stock");
        await OpenRemoval();
        await Click(Visible<NBackButton>().Single(b => b.Name == "Close" && b.IsEnabled));
        await Until(() => !Visible<NDeckCardSelectScreen>().Any(), "return from cancel");
        Check(Shop.Inventory.IsOpen && Stock.BlitzChoicesRemaining == 3 && Shelf() == shelf &&
              Hero.Deck.Cards.Count == StartingCards && Hero.Gold == gold, "Cancel left three choices and the original deck");
        await BuyRemoval(gold, used);
        var bought = Shelf();
        await CloseShelf();
        await OpenShelf();
        Check(Shelf() == bought && Stock.BlitzChoicesRemaining == 2 && Hero.Deck.Cards.Count == StartingCards - 1,
            "Reopened shelf retained the used item and two choices");
        Snapshot("1-reopened");
        await CloseShelf();

        await Reload(First);
        CheckRoom(First, original);
        Check(Hero.Deck.Cards.Count == StartingCards && Hero.Gold == gold && Shelf() == shelf,
            "Entry save restored the original deck, three choices and the same stock");
        await OpenShelf();
        Snapshot("1-reloaded");
        await BuyRemoval(gold, used);
        await CloseShelf();
        await Proceed(First);
        Snapshot("1-after");
        await Travel(Next);
        Check(Run.CurrentRoom is CombatRoom && Hero.Deck.Cards.Count == StartingCards - 1,
            "Next floor opened a normal combat with one card removed");
        await Reload(Next);
        Check(Run.CurrentRoom is CombatRoom && Hero.Deck.Cards.Count == StartingCards - 1 && Hero.Gold == gold &&
              Hero.ExtraFields.CardShopRemovalsUsed == used && StockRetired(First),
            "Next-floor reload retained removal and retired the other stop");
        Snapshot("1-next-reloaded");
    }

    private static async Task StartRun(string seed, bool save)
    {
        var rng = new Rng(StringHelper.GetDeterministicHashCode(seed), "act_selection");
        var acts = ActModel.GetRandomList(rng, UnlockState.all, false).ToList();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        await Game.StartNewSingleplayerRun(player, save, acts, [], seed, Mode, false, Ascension);
        await Wait(1);
        CheckMode();
    }

    private static void CheckMode()
    {
        Check(Run.GameMode == Mode && Run.AscensionLevel == Ascension && Run.Players.Count == 1 &&
              (!Dread || Run.Dominion != null && Run.Dominion.Id == Run.Act.DominionBossEncounter.GetDominion()?.Id),
            $"Singleplayer {Mode} A{Ascension}, dominion={Run.Dominion?.Id}");
    }

    private static void SimulateFloors(int[] cols)
    {
        var run = Run;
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
    }

    private static async Task Approach(string seed, int[] cols, MapCoord[] expected, string? snapshot = null)
    {
        SimulateFloors(cols);
        Map.SetTravelEnabled(true);
        Map.Open(true);
        RecalculateTravelability(Map);
        await Wait(1.2);
        Check(Modal == null, $"No repeated tutorial on seed {seed} map");
        var (stops, met) = Display();
        Check(stops.SequenceEqual(expected) && met == null && HasOverlay(),
            $"Seed {seed} after {cols.Length} simulated floors, route {string.Join(" ", stops)}");
        Snapshot(snapshot ?? seed + "-map");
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
        Check(Modal == null, $"No outstanding tutorial in the shop at {at}");
        CheckMode();
        Check(Run.CurrentMapPoint?.PointType == original &&
              Run.CurrentMapCoord == at && Run.CurrentRoom is MerchantRoom && Run.CurrentRoomCount == 1 &&
              Run.CurrentMapPointHistoryEntry?.MapPointType == MapPointType.Shop && StockRetired(at) &&
              TopBar(Visible<NTopBarRoomIcon>().Single()) == MapPointType.Shop,
            $"{original} {at} became a single shop, map preserved and later stops retired");
        Check(Shop.IsVisibleInTree() && Shop.MerchantButton.IsEnabled && Shop.ProceedButton.IsEnabled &&
              !Shop.Inventory.IsOpen &&
              Stock is { IsBlitzShop: true, BlitzEntries.Count: 6, BlitzChoicesRemaining: 3 } &&
              Stock.BlitzEntries.All(e => e.Cost == 0) && Stock.BlitzEntries.Take(5).All(e => !e.IsCursed) &&
              Stock.BlitzEntries[^1].IsCursed, "Merchant and proceed enabled, shelf closed, five regular items plus one cursed");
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

    private static async Task BuyRemoval(int gold, int used, int remaining = 2)
    {
        await OpenRemoval();
        var card = Visible<NGridCardHolder>().First(c => c.CardModel?.Id.ToString() == "CARD.STRIKE_IRONCLAD");
        await Click(card.Hitbox);
        await Click(Visible<NConfirmButton>().Single(b => b.Name == "PreviewConfirm" && b.IsEnabled));
        await Until(() => Stock.BlitzChoicesRemaining == remaining && !Visible<NDeckCardSelectScreen>().Any(), "settled removal");
        await Wait(1.6);
        Check(Hero.Deck.Cards.Count == StartingCards - 1 && Hero.Gold == gold && Hero.ExtraFields.CardShopRemovalsUsed == used &&
              !Stock.BlitzEntries.OfType<BlitzMerchantCardRemovalEntry>().Single().IsStocked,
            $"Removed one card, choices={remaining}, gold={gold}, paid removals={used}");
    }

    private static async Task Proceed(MapCoord at)
    {
        await Click(Shop.ProceedButton);
        Check(Map.IsOpen && Modal == null && HasOverlay() && StockRetired(at),
            "Proceed opened map with only the visited stop and no tutorial");
    }

    private static string SavePath => Path.Combine(Work, "profile/default/1/modded/profile1/saves/current_run.save");

    private static async Task Reload(MapCoord at, string? evidence = null)
    {
        if (SaveManager.Instance.CurrentRunSaveTask is { } saving) await saving;
        var old = Run;
        Check(SaveManager.Instance.HasRunSave && new FileInfo(SavePath).Length > 0, $"Disk save exists at floor {at.row}");
        if (evidence != null) File.Copy(SavePath, Path.Combine(Work, "evidence", evidence + ".save"));
        await Game.ReturnToMainMenu();
        await Wait(1);
        await Continue(Game.MainMenu!);
        await Wait(1);
        Check(!ReferenceEquals(old, Run) && Run.CurrentMapCoord == at && Run.Map is SavedActMap,
            $"Main menu continued a saved map at {at}");
        CheckMode();
    }

    private static int OverlayCount() =>
        Map.GetNode("TheMap/Points").GetChildren().Count(n => n.Name == "WanderingMerchantRoute");

    private static bool HasOverlay() => OverlayCount() == 1;

    private static bool StockRetired(MapCoord at)
    {
        var (stops, met) = Display();
        return met == at && stops is [var only] && only == at;
    }

    // Read the release assembly's internal display without rebuilding or replacing it.
    private static object? ReadDisplay()
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "WanderingMerchant");
        return assembly.GetType("WanderingMerchant.Journey", true)!
            .GetMethod("GetDisplay", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
    }

    private static (MapCoord[] Stops, MapCoord? Met) Display()
    {
        var display = ReadDisplay() ?? throw new Exception("No merchant display");
        var type = display.GetType();
        return ((MapCoord[])type.GetProperty("Stops")!.GetValue(display)!,
            (MapCoord?)type.GetProperty("Met")!.GetValue(display));
    }

    private static IEnumerable<T> Visible<T>() where T : Control =>
        View.FindChildren("*", recursive: true, owned: false).OfType<T>().Where(c => c.IsVisibleInTree());

    // Push events to this viewport only. The desktop pointer never moves.
    private static async Task Click(Control target, double settle = 1, Vector2? position = null)
    {
        // The popup and back button can still be sliding into place. Wait for
        // the expected hit before sending a single press and release.
        Vector2 at;
        for (int attempt = 0; ; attempt++)
        {
            at = position ?? target.GetGlobalTransformWithCanvas() * (target.Size * .5f);
            View.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at, Relative = Vector2.One }, true);
            await Wait(.15);
            var hit = View.GuiGetHoveredControl();
            if (hit == target || (hit != null && target.IsAncestorOf(hit))) break;
            if (attempt >= 9) throw new Exception($"Expected {target.GetPath()} at {at}, hit {hit?.GetPath()}");
        }
        Log($"Click {target.GetType().Name} {target.Name} at {at}");
        foreach (bool down in new[] { true, false })
            View.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = at,
                GlobalPosition = at, Pressed = down, ButtonMask = down ? MouseButtonMask.Left : 0 }, true);
        await Wait(settle);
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
