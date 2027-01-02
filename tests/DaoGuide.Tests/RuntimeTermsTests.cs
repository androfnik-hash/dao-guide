using DaoGuide;

internal static class RuntimeTermsTests
{
    internal static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "DaoGuide-terms-" + Guid.NewGuid().ToString("N"));
        string directory = Path.Combine(root, "DaoGuide");
        string marker = Path.Combine(directory, "runtime-terms.txt");
        string progress = Path.Combine(directory, "progress.json");
        try
        {
            check(!RuntimeTermsAcceptance.IsAccepted(root), "Runtime terms first launch requires explicit consent");
            check(!RuntimeTermsAcceptance.Record(root, false) && !Directory.Exists(directory),
                "Runtime terms decline does not create acceptance or profile");
            Directory.CreateDirectory(directory);
            File.WriteAllText(progress, """{"Version":2,"Favorites":["setup"],"Checked":[],"Hidden":[]}""");
            string original = File.ReadAllText(progress);
            check(RuntimeTermsAcceptance.Record(root, true) && RuntimeTermsAcceptance.IsAccepted(root),
                "Runtime terms explicit acceptance persisted");
            check(File.ReadAllText(progress) == original, "Runtime terms do not alter progress");
            File.WriteAllText(marker, "obsolete-terms-v0");
            check(!RuntimeTermsAcceptance.IsAccepted(root), "Runtime terms require renewed consent after version change");
            check(!RuntimeTermsAcceptance.Record(root, false) && File.ReadAllText(marker) == "obsolete-terms-v0",
                "Runtime terms decline preserves stale marker without permitting entry");
            check(RuntimeTermsAcceptance.Record(root, true) && RuntimeTermsAcceptance.IsAccepted(root),
                "Runtime terms accepted current version replaces stale marker");
            File.Delete(marker);
            Directory.CreateDirectory(marker);
            check(!RuntimeTermsAcceptance.Record(root, true) && !RuntimeTermsAcceptance.IsAccepted(root),
                "Runtime terms write failure denies entry");
            check(File.ReadAllText(progress) == original, "Runtime terms write refusal leaves progress untouched");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
