using Godot;
using MegaCrit.Sts2.Core.Saves;

namespace WanderingMerchant;

internal enum TutorialStep { Welcome, Map, Shop, Done }

internal static class TutorialProgress
{
    private static ProgressFile? _active;

    static TutorialProgress()
    {
        SaveManager.Instance.ProfileIdChanged += _ => _active = null;
    }

    internal static TutorialStep Current => Active()?.Step ?? TutorialStep.Done;
    internal static void Set(TutorialStep step) => Active()?.Set(step);

    private static ProgressFile? Active()
    {
        if (_active != null) return _active;
        var saves = SaveManager.Instance;
        if (!saves.IsProfileInitialized) return null;

        // Use the game's account and profile layout, but keep this file local
        // and separate from native progress, cloud sync and run saves.
        string path = UserDataPathProvider.GetProfileScopedPath(saves.CurrentProfileId, "WanderingMerchant/tutorial.txt");
        return _active = new ProgressFile(ProjectSettings.GlobalizePath(path));
    }

    internal sealed class ProgressFile(string path)
    {
        internal TutorialStep Step { get; private set; } = Read(path);

        private static TutorialStep Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return TutorialStep.Welcome;
                string text = File.ReadAllText(path).Trim();
                if (Enum.TryParse<TutorialStep>(text, out var step) && Enum.IsDefined(step)) return step;
                ModLog.Warn("Unrecognized tutorial progress. Restarting the tutorial.");
            }
            catch (Exception error)
            {
                ModLog.Warn($"Could not read tutorial progress. {error.Message}");
            }
            return TutorialStep.Welcome;
        }

        internal void Set(TutorialStep step)
        {
            // A delayed popup callback must never undo a skip or completion.
            if (step <= Step) return;
            Step = step;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", step.ToString());
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception error)
            {
                ModLog.Warn($"Could not save tutorial progress. {error.Message}");
            }
        }
    }
}
