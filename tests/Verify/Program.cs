using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;
using WanderingMerchant;

internal static partial class Program
{
    [ModuleInitializer]
    internal static void LocateAssemblies()
    {
        // Use the exact installation selected by MSBuild, even if STS2_DIR has since changed.
        string dir = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "Sts2Dir").Value!;
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            string path = Path.GetFullPath(Path.Combine(dir, name.Name + ".dll"));
            return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
        };
    }

    private static void Set(object instance, string field, object? value)
    {
        var info = instance.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingFieldException(instance.GetType().Name, field);
        info.SetValue(instance, value);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static int Main(string[] args)
    {
        try
        {
            const string usage = "Usage: Verify [count] | (--maps count [--start first] | --seed seed) [--ascension 0..10] [--report file.json] [--gpu | --check-gpu] [--spoils-map]";
            // Explicit --option=value allows literal seeds and paths starting with "--".
            int i = 1;
            static string Name(string option) => option.Split('=', 2)[0];
            string ReadValue(string option)
            {
                int separator = option.IndexOf('=');
                string? value = null;
                if (separator >= 0) value = option[(separator + 1)..];
                else if (i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal)) value = args[i++];
                if (string.IsNullOrWhiteSpace(value))
                    throw new ArgumentException($"Missing value for {Name(option)}. For a literal starting with -- use --option=value. {usage}");
                return value;
            }

            string? command = args.Length == 0 ? null : Name(args[0]);
            bool mapsOnly = command is "--maps" or "--seed";
            Check(mapsOnly || args.Length <= 1, usage);
            string? seed = command == "--seed" ? ReadValue(args[0]) : null;
            int seeds = seed != null ? 1 : 10;
            if (args.Length > 0 && seed == null)
                Check(int.TryParse(mapsOnly ? ReadValue(args[0]) : args[0], out seeds) && seeds > 0, usage);
            string? report = null;
            int? ascension = null;
            int? start = null;
            string? gpuMode = null;
            bool spoilsMap = false;
            while (i < args.Length)
            {
                string option = args[i++];
                if (option == "--spoils-map" && !spoilsMap)
                {
                    spoilsMap = true;
                    continue;
                }
                if (option is "--gpu" or "--check-gpu" && gpuMode == null)
                {
                    gpuMode = option;
                    continue;
                }
                Check(Name(option) is "--report" or "--ascension" or "--start", usage);
                string arg = ReadValue(option);
                option = Name(option);
                if (option == "--report" && report == null)
                    report = arg;
                else if (option == "--ascension" && ascension == null && int.TryParse(arg, out int level) && level is >= 0 and <= 10)
                    ascension = level;
                else if (option == "--start" && seed == null && start == null && int.TryParse(arg, out int first) && first > 0)
                    start = first;
                else throw new ArgumentException(usage);
            }
            if (!mapsOnly) InstallEarlierTravelHook();
            Initialize();
            if (!mapsOnly)
            {
                CheckNativeRuns();
                CheckOverlayExamples();
                CheckSeedInputs();
                CheckFirstMeetings();
                CheckJourney();
                CheckGoldenCompass();
                CheckStock();
                CheckMerchantRoom();
                CheckMerchantVictory();
                CheckTutorialProgress();
            }
            using (var gpu = gpuMode == null ? null : new GpuSegments(gpuMode == "--check-gpu"))
            {
                CheckMaps(seeds, seed, report, ascension ?? 0, start ?? 1, gpuMode, spoilsMap);
                gpu?.Summary();
            }
            if (!mapsOnly) CheckNativeMerchantTravel();
            Console.WriteLine("PASS");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"FAIL: {e}");
            return 1;
        }
    }

    // No Steam, user profile, Godot window, or disk saves are involved.
    private static void Initialize()
    {
        ModLog.Offline = true;
        var saves = (SaveManager)RuntimeHelpers.GetUninitializedObject(typeof(SaveManager));
        var io = new MockGodotFileIo("user://merchant-verify");
        // ToSave asks for v0.115.0's run schema. Registering all migrations
        // would also initialize controller bindings, which require Godot.
        var migrations = (MigrationManager)RuntimeHelpers.GetUninitializedObject(typeof(MigrationManager));
        Set(migrations, "_latestVersions", new Dictionary<Type, int> { [typeof(SerializableRun)] = 22 });
        Set(saves, "_migrationManager", migrations);
        Set(saves, "_runSaveManager", new RunSaveManager(1, io, null!));
        var progress = new ProgressState();
        var progressStore = new ProgressSaveManager(1, io, null!);
        Set(progressStore, "<Progress>k__BackingField", progress);
        Set(saves, "_progressSaveManager", progressStore);
        SaveManager.MockInstanceForTesting(saves);

        var models = typeof(AbstractModel).Assembly.GetTypes().Concat(typeof(ModEntry).Assembly.GetTypes())
            .Where(t => !t.IsAbstract && typeof(AbstractModel).IsAssignableFrom(t)
                && t.GetConstructor(Type.EmptyTypes) != null).ToArray();
        ModelDb.Init(models);
        var modState = typeof(ModManager).GetProperty("State", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        modState.SetValue(null, Enum.Parse(modState.PropertyType, "Initialized"));
        foreach (var act in models.Where(t => typeof(ActModel).IsAssignableFrom(t)))
            progress.MarkActAsSeen(ModelDb.GetId(act));
        progress.GetOrCreateCharacterStats(ModelId.Deserialize("CHARACTER.IRONCLAD")).StandardStats.TotalWins = 100;

        var manager = RunManager.Instance;
        var sync = (MapSelectionSynchronizer)RuntimeHelpers.GetUninitializedObject(typeof(MapSelectionSynchronizer));
        GC.SuppressFinalize(sync);
        Set(sync, "_votes", new List<MapVote?>());
        Set(manager, "<MapSelectionSynchronizer>k__BackingField", sync);
        Set(manager, "<NetService>k__BackingField", RuntimeHelpers.GetUninitializedObject(typeof(NetSingleplayerGameService)));

        ModEntry.Initialize();
        var patched = new Harmony("wanderingmerchant.blitz").GetPatchedMethods().ToArray();
        foreach (string type in new[] { "NMapScreen", "PlayerRngSet" })
            Check(patched.Any(m => m.DeclaringType?.Name == type), $"Missing Harmony patches for {type}.");
        var arrival = AccessTools.Method(typeof(RunManager), nameof(RunManager.EnterMapPointInternal));
        Check(patched.Contains(AccessTools.AsyncMoveNext(arrival)), "Missing async room selection patch.");
        Check(patched.Contains(AccessTools.Method(typeof(RunManager), "CreateRoom")), "Missing CreateRoom patch.");
        Check(patched.Contains(AccessTools.Method(typeof(FoulPotion), "OnUse"))
            && patched.Contains(AccessTools.PropertyGetter(typeof(FoulPotion), nameof(FoulPotion.PassesCustomUsabilityCheck))),
            "Missing Foul Potion merchant challenge hooks.");
        Check(!patched.Any(m => m.DeclaringType?.Name == "NRewardsScreen"), "Obsolete combat reward hook.");
    }

    private static string CanonicalSeed(string raw) => SeedHelper.CanonicalizeSeed(raw);

    private static RunState NewRun(string seed, int ascension, ModifierModel[] modifiers, GameMode mode = GameMode.Standard)
    {
        var rng = new Rng(StringHelper.GetDeterministicHashCode(seed), "act_selection");
        var acts = ActModel.GetRandomList(rng, UnlockState.all, false).Select(a => a.ToMutable()).ToList();
        return RunState.CreateForNewRun(modifiers: modifiers, players: [Player.CreateForNewRun<Ironclad>(UnlockState.all, 1)],
            seed: seed, acts: acts, gameMode: mode, isCustom: modifiers.Length > 0, ascensionLevel: ascension);
    }

    private static RunState CreateRun(string seed, int ascension = 0, params ModifierModel[] modifiers)
    {
        var run = NewRun(seed, ascension, modifiers);
        var manager = RunManager.Instance;
        Set(manager, "<State>k__BackingField", run);
        Set(manager, "<AscensionManager>k__BackingField", new AscensionManager(run.GameMode, run.AscensionLevel));
        InitializeNativeRun(manager, run);
        manager.GenerateRooms();
        return run;
    }
}
