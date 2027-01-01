using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace WanderingMerchant;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    private const string HarmonyId = "wanderingmerchant.blitz";
    private static bool _loaded;

    public static void Initialize()
    {
        if (_loaded) return;
        var harmony = new Harmony(HarmonyId);
        try
        {
            harmony.PatchAll(typeof(ModEntry).Assembly);
            _loaded = true;
            ModLog.Info($"Loaded v{typeof(ModEntry).Assembly.GetName().Version} with {harmony.GetPatchedMethods().Count()} hooks.");
        }
        catch
        {
            _loaded = false;
            try { harmony.UnpatchAll(HarmonyId); }
            catch (Exception error) { ModLog.Warn($"Could not remove partial patches. {error}"); }
            throw; // The loader ignores initializer return values and reports exceptions.
        }
    }
}

internal static class ModLog
{
    public static bool Offline { get; set; }
    public static void Info(string text) => Write(text, false);
    public static void Warn(string text) => Write(text, true);

    private static void Write(string text, bool warn)
    {
        string line = $"[WanderingMerchant] {text}";
        if (Offline) { Console.WriteLine(line); return; }
        try
        {
            if (warn) Log.Warn(line);
            else Log.Info(line);
        }
        catch { Console.WriteLine(line); }
    }
}

internal static class I18n
{
    public static string Text(string zh, string en) =>
        LocManager.Instance?.Language is "zhs" or "zht" ? zh : en;
}
