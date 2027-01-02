using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DaoGuide;

static class SetupWizardTests
{
    static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Text.Json.JsonException) { return true; }
    }

    public static void Run(Action<bool,string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "dao-wizard-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(root, "game"), docs = Path.Combine(root, "BioWare", "Dragon Age");
        string store = Path.Combine(root, "Local", "DaoGuide"), path = Path.Combine(store, "setup-wizard.json");
        Directory.CreateDirectory(Path.Combine(game, "bin_ship"));
        Directory.CreateDirectory(Path.Combine(game, "packages", "core"));
        Directory.CreateDirectory(docs);
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386,
            imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Bit32Machine),
            new MetadataRootBuilder(new MetadataBuilder()), new BlobBuilder());
        var bytes = new BlobBuilder(); builder.Serialize(bytes);
        File.WriteAllBytes(Path.Combine(game, "bin_ship", "DAOrigins.exe"), bytes.ToArray());
        var prep = new Preparation(game, docs, store, () => false);
        var wizard = SetupWizard.Load(path);
        check(SetupWizard.Steps.Count == 8 && SetupWizard.Steps.Select(s => s.Id).Distinct().Count() == 8
            && wizard.Index == 0 && !File.Exists(path), "Wizard initial step is read-only");
        check(Rejected(() => wizard.Advance(WizardCompletion.Manual)) && wizard.Index == 0, "Wizard requires valid paths");
        wizard.AcceptPaths(prep);
        wizard.Save(path);
        check(wizard.PageIndex == 1 && SetupWizard.PageTitles.Count == 5, "Five logical pages preserve v1 storage");
        check(wizard.Index == 1 && wizard.CompletionAt(0) == WizardCompletion.Manual, "Wizard accepts valid paths");
        wizard.Advance(WizardCompletion.Skipped);
        wizard.Advance(WizardCompletion.Manual);
        wizard.Save(path);
        var reopened = SetupWizard.Load(path);
        check(reopened.Index == 3 && reopened.CompletionAt(1) == WizardCompletion.Skipped
            && reopened.CompletionAt(2) == WizardCompletion.Manual && reopened.Game == prep.Game, "Wizard resume preserves manual and skipped status");
        reopened.Back();
        check(reopened.Index == 2, "Wizard back");
        reopened.OpenPaths();
        reopened.AcceptPaths(prep);
        check(reopened.CompletionAt(1) == WizardCompletion.Skipped, "Same paths retain manual decisions");
        var grouped = SetupWizard.Load(path);
        grouped.ValidateResume(store);
        check(grouped.PageIndex == 2, "Legacy language index maps to grouped Russian page");
        grouped.BackPage();
        check(grouped.PageIndex == 1, "Grouped back returns to DLC");
        string packages = Directory.CreateDirectory(Path.Combine(root, "Packages")).FullName;
        grouped.SetPackageRoot(packages); grouped.Save(path);
        check(SetupWizard.Load(path).PackageRoot == packages && Rejected(() => grouped.SetPackageRoot("relative")), "Prepared package root persists safely");
        grouped.AdvancePage(WizardCompletion.Manual);
        check(grouped.PageIndex == 2 && grouped.CompletionAt(1) == WizardCompletion.Skipped
            && grouped.CompletionAt(2) == WizardCompletion.Manual && grouped.CompletionAt(5) == WizardCompletion.Manual,
            "Grouped advance preserves prior skip/manual marks and includes Tale");
        grouped.AdvancePage(WizardCompletion.Skipped);
        check(grouped.PageIndex == 3 && grouped.CompletionAt(3) == WizardCompletion.Skipped
            && grouped.CompletionAt(4) == WizardCompletion.Skipped, "Grouped Russian skip marks both legacy IDs");
        grouped.AdvancePage(WizardCompletion.Manual);
        grouped.AdvancePage(WizardCompletion.Manual);
        check(grouped.Finished && grouped.PageIndex == 4, "Grouped wizard ends on the fifth page");
        string docs2 = Path.Combine(root, "Other", "BioWare", "Dragon Age");
        Directory.CreateDirectory(docs2);
        reopened.OpenPaths();
        reopened.AcceptPaths(new Preparation(game, docs2, store, () => false));
        check(reopened.Index == 1 && reopened.CompletionAt(1) == WizardCompletion.Pending && reopened.CompletionAt(2) == WizardCompletion.Pending, "Path change invalidates all later decisions");
        reopened.Save(path);
        check(reopened.ValidateResume(store) != null, "Wizard revalidates saved paths");
        File.Move(Path.Combine(game, "bin_ship", "DAOrigins.exe"), Path.Combine(game, "bin_ship", "missing.exe"));
        check(reopened.ValidateResume(store) == null && reopened.Index == 0 && reopened.CompletionAt(0) == WizardCompletion.Pending, "Missing saved path returns to selection");
        File.Move(Path.Combine(game, "bin_ship", "missing.exe"), Path.Combine(game, "bin_ship", "DAOrigins.exe"));
        File.WriteAllText(path, "{");
        var corrupt = SetupWizard.Load(path);
        check(corrupt.Recovered && corrupt.Index == 0 && File.ReadAllText(path) == "{", "Corrupt wizard preserved until explicit save");
        corrupt.AcceptPaths(prep);
        corrupt.Save(path);
        check(Directory.EnumerateFiles(store, "setup-wizard.json.corrupt-*").Any(p => File.ReadAllText(p) == "{") && SetupWizard.Load(path).Index == 1, "Corrupt wizard backed up atomically");
        File.WriteAllText(path, new string('x', 65537));
        check(SetupWizard.Load(path).Recovered, "Oversized wizard state bounded");
        string prefs = Path.Combine(store, "setup-preferences.txt");
        File.WriteAllText(prefs, "base-ru" + Environment.NewLine + "bonus" + Environment.NewLine + "bonus" + Environment.NewLine + "untrusted.exe");
        check(SetupWizardPreferences.Read(prefs).SequenceEqual(["bonus", "base-ru"]), "Installer preferences accept only known reminder IDs in step order");
        File.WriteAllText(prefs, new string('x', 8193));
        check(SetupWizardPreferences.Read(prefs).Count == 0, "Installer preference file bounded");
        Directory.CreateDirectory(Path.Combine(game, "redist"));
        string tool = Path.Combine(game, "redist", "DAOU_UpdateAddinsXML_Steam.exe");
        File.WriteAllBytes(tool, bytes.ToArray());
        int launches = 0;
        var runner = new PreparationToolRunner(prep, start =>
        {
            check(start.FileName == tool && !start.UseShellExecute && start.Arguments.Length == 0
                && start.Verb.Length == 0 && start.WorkingDirectory == Path.GetDirectoryName(tool), "Tool exact local launch contract");
            launches++;
        });
        check(!runner.Run(GameTool.DlcRegistration, false) && launches == 0, "Tool decline does not start");
        check(Rejected(() => runner.Run((GameTool)123, true)) && launches == 0, "Unknown tool rejected");
        if (OperatingSystem.IsWindows())
        {
            check(runner.Run(GameTool.DlcRegistration, true) && launches == 1, "Tool validated mock execution");
            File.WriteAllText(tool + ":test", "blocked");
            check(Rejected(() => runner.Run(GameTool.DlcRegistration, true)) && launches == 1, "Tool ADS rejected");
            File.Delete(tool + ":test");
            File.WriteAllText(tool, "not PE");
            check(Rejected(() => runner.Run(GameTool.DlcRegistration, true)) && launches == 1, "Invalid tool PE rejected");
            check(Rejected(() => runner.Run(GameTool.DlcService, true)), "Missing tool rejected");
        }
        check(!File.Exists(Path.Combine(store, "progress.json")) && !File.Exists(Path.Combine(docs, "Settings", "DragonAge.ini")), "Wizard never writes game or progress");
        Directory.Delete(root, true);
    }
}