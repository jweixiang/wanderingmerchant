using System.Reflection;
using MegaCrit.Sts2.Core.Runs;

namespace WanderingMerchant;

internal static class ActSeed
{
    private delegate bool TryGetActSeedText(RunState run, int act, out string seed);

    // Discover only loaded mods, when the final map is available. Stitch adopts saved
    // runs after InitializeSavedRun and can load after us. Never cache a run's answer.
    private static Type? FindStitch() => AppDomain.CurrentDomain.GetAssemblies()
        .FirstOrDefault(a => a.GetName().Name == "StitchtheSpire2")
        ?.GetType("StitchtheSpire2.Core.StitchState");

    internal static string Resolve(RunState run, Func<Type?>? findStitch = null)
    {
        string opening = run.Rng.StringSeed;
        if (!run.IsCustomGame || run.CurrentActIndex is not (1 or 2)) return opening;

        try
        {
            // Stitch checks ownership and supplies the map seed even if the room
            // replay failed and the run/player streams still use the opening seed.
            var method = (findStitch ?? FindStitch)()?.GetMethod(nameof(TryGetActSeedText),
                BindingFlags.Static | BindingFlags.Public,
                [typeof(RunState), typeof(int), typeof(string).MakeByRefType()]);
            if (method?.ReturnType == typeof(bool) && method.GetParameters()[2].IsOut &&
                method.CreateDelegate<TryGetActSeedText>()(run, run.CurrentActIndex, out string seed) &&
                !string.IsNullOrWhiteSpace(seed))
                return seed;
        }
        catch (Exception error)
        {
            ModLog.Warn($"Unable to read the Stitch act seed. Using the opening seed. {error.Message}");
        }
        return opening;
    }
}
