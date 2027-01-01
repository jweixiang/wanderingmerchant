using WanderingMerchant;
using ProgressFile = WanderingMerchant.TutorialProgress.ProgressFile;

internal static partial class Program
{
    private static void CheckTutorialProgress()
    {
        var root = Directory.CreateTempSubdirectory("WanderingMerchant-");
        try
        {
            string first = Path.Combine(root.FullName, "profile1", "WanderingMerchant", "tutorial.txt");
            string second = Path.Combine(root.FullName, "profile2", "WanderingMerchant", "tutorial.txt");
            var file = new ProgressFile(first);
            Check(file.Step == TutorialStep.Welcome && !File.Exists(first), "A fresh profile should start without a file.");
            foreach (var step in new[] { TutorialStep.Map, TutorialStep.Shop, TutorialStep.Done })
            {
                file.Set(step);
                file = new ProgressFile(first);
                Check(file.Step == step, $"Tutorial did not resume at {step}.");
            }

            var other = new ProgressFile(second);
            Check(other.Step == TutorialStep.Welcome, "Tutorial completion leaked across profiles.");
            other.Set(TutorialStep.Done);
            other.Set(TutorialStep.Map);
            Check(new ProgressFile(second).Step == TutorialStep.Done, "A skipped tutorial was restarted.");

            File.WriteAllText(first, "999");
            Check(file.Step == TutorialStep.Done && new ProgressFile(first).Step == TutorialStep.Welcome,
                "Cached progress or recovery from an invalid file failed.");
            var blocked = new ProgressFile(Path.Combine(second, "tutorial.txt"));
            blocked.Set(TutorialStep.Done);
            Check(blocked.Step == TutorialStep.Done, "A failed write should preserve the session's progress.");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
