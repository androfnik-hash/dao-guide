using System.Text;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DaoGuide;

static class PreparationTests
{
    static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return true; }
    }

    public static void Run(Action<bool,string> check)
    {
        check(Preparation.BlockingProcessNames.Contains("DAOriginsLauncher") && Preparation.BlockingProcessNames.Contains("DAOriginsConfig") && Preparation.BlockingProcessNames.Contains("DAOrigins") && Preparation.BlockingProcessNames.Contains("DAUpdater"),"DAO launcher/configurator/updater process guards included");
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var steam = Path.Combine(root, "Steam");
        var library = Path.Combine(root, "Вторая библиотека");
        var game = Path.Combine(library, "steamapps", "common", Preparation.Edition);
        var docs = Path.Combine(root, "BioWare", "Dragon Age");
        var ini = Path.Combine(docs, "Settings", "DragonAge.ini");
        var store = Path.Combine(root, "Local", "DaoGuide");
        Directory.CreateDirectory(Path.GetDirectoryName(ini)!);
        Directory.CreateDirectory(Path.Combine(game, "bin_ship"));
        Directory.CreateDirectory(Path.Combine(game, "packages", "core", "override", "PatchFixRuDAO"));
        Directory.CreateDirectory(Path.Combine(game, "AddIns", "DAO_PRC_LEL"));
        Directory.CreateDirectory(Path.Combine(game, "redist"));
        File.WriteAllText(Path.Combine(game, "redist", "DAUServiceSetup_Steam.exe"), "not executable");
        var exe = Path.Combine(game, "bin_ship", "DAOrigins.exe");
        File.WriteAllText(exe, "invalid");
        File.WriteAllText(ini, "[Game Options]\nLocale=en-us\nVOLanguage=en-us\n");
        check(Rejected(() => new Preparation(game, docs, store, () => false)), "Invalid PE refused");
        void WriteHeader(bool laa)
        {
            var flags = Characteristics.ExecutableImage | Characteristics.Bit32Machine;
            if (laa) flags |= Characteristics.LargeAddressAware;
            var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386, imageCharacteristics: flags),
                new MetadataRootBuilder(new MetadataBuilder()), new BlobBuilder());
            var file = new BlobBuilder();
            builder.Serialize(file);
            File.WriteAllBytes(exe, file.ToArray());
        }
        WriteHeader(false);
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"),
            "\"path\" \"" + library.Replace("\\", "\\\\") + "\"");
        var manifest = Path.Combine(library, "steamapps", "appmanifest_47810.acf");
        File.WriteAllText(manifest, "\"installdir\" \"Dragon Age Ultimate Edition\"");
        check(Preparation.FindGames(steam).SequenceEqual([game]), "Steam secondary library");
        File.WriteAllText(manifest, "\"installdir\" \"..\\outside\"");
        check(Preparation.FindGames(steam).Count == 0, "Manifest traversal refused");
        var prep = new Preparation(game, docs, store, () => false);
        check(prep.Diagnostics().First() == "LAA / 4GB · не установлен", "PE32 LAA clear");
        WriteHeader(true);
        check(prep.Diagnostics().First() == "LAA / 4GB · обнаружен", "PE32 LAA set");
        check(Rejected(() => new Preparation(game, root, store, () => false))
            && Rejected(() => new Preparation(game, docs + "\\..\\Dragon Age", store, () => false)), "Foreign paths refused");
        check(prep.Diagnostics().Any(s => s.Contains("PatchFixRuDAO") && s.Contains("обнаружен"))
            && prep.Diagnostics().Any(s => s.Contains("DAO_PRC_LEL")), "DLC and mod locations");
        var catalog = prep.ComponentCatalog();
        check(catalog.Count == 9 && catalog.Select(c => c.Component.Id).Distinct().Count() == 9, "Catalog unique IDs and complete scope");
        check(catalog.All(c => Guide.IsAllowed(c.Component.SourceUrl) && c.Component.Author.Length > 0
            && c.Component.Version.Length > 0 && c.Component.Rights.Length > 0), "Catalog provenance and rights");
        check(catalog.Single(c => c.Component.Id == "laa").Status == ComponentStatus.Detected
            && catalog.Single(c => c.Component.Id == "fix-ru").Status == ComponentStatus.Detected
            && catalog.Single(c => c.Component.Id == "tale").Status == ComponentStatus.Absent
            && catalog.Single(c => c.Component.Id == "fix-multi").Status == ComponentStatus.Absent, "Conservative installation indicators");
        check(ComponentCatalog.Unchecked().All(c => c.Status == ComponentStatus.Unknown), "Catalog works before path selection");
        check(catalog.Where(c => c.Component.Id is "fix-ru" or "fix-multi").All(c => c.Component.Note.Contains("Не совмещать")), "Alternative fixes warning");
        check(catalog.Single(c => c.Component.Id == "localisation-dlc").Status == ComponentStatus.Unknown, "Unverified DLC localisation stays unknown");
        WriteHeader(false);
        check(prep.ComponentCatalog().Single(c => c.Component.Id == "laa").Status == ComponentStatus.Absent, "Catalog LAA clear");
        WriteHeader(true);
        var originalCatalogIni = File.ReadAllBytes(ini);
        _ = prep.ComponentCatalog();
        check(originalCatalogIni.SequenceEqual(File.ReadAllBytes(ini)) && !Directory.Exists(store), "Catalog remains read-only");

        var missingDocs = Path.Combine(root, "Missing", "BioWare", "Dragon Age");
        var missingPrep = new Preparation(game, missingDocs, store, () => false);
        check(missingPrep.ComponentCatalog().Single(c => c.Component.Id == "tale").Status == ComponentStatus.Unknown,
            "Missing root does not imply absence");
        Directory.CreateDirectory(Path.Combine(game, "packages", "core", "audio", "vo", "ru-ru"));
        check(prep.ComponentCatalog().Single(c => c.Component.Id == "localisation-base").Status == ComponentStatus.Detected
            && prep.ComponentCatalog().Single(c => c.Component.Id == "localisation-dlc").Status == ComponentStatus.Unknown,
            "Partial base localisation never proves DLC localisation");
        check(catalog.Where(c => c.Component.Id.StartsWith("fix-") || c.Component.Id == "ftg")
            .All(c => new Uri(c.Component.SourceUrl).Host == "www.nexusmods.com"), "Mod references only Nexus");
        check(!Guide.IsAllowed("https://help.ea.com.invalid/") && !Guide.IsAllowed("https://help.ea.com@invalid.example/"),
            "EA documentation host exact and no user credentials");

        var initial = "[Game Options]\r\n; тест\r\n  Locale = en-us  ; text\r\nVOLanguage=en-us\r\nDisableIntroMovies=0\r\nOther=3\r\n";
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode, new UTF8Encoding(false) })
        {
            File.WriteAllText(ini, initial, encoding);
            var original = File.ReadAllBytes(ini);
            var plan = prep.Plan("ru-ru", null, true);
            check(plan.Changes.Count == 2 && original.SequenceEqual(File.ReadAllBytes(ini)) && prep.Latest() == null, "Read-only plan");
            prep.Apply(plan);
            check(File.ReadAllText(ini) == initial.Replace("Locale = en-us", "Locale = ru-ru")
                .Replace("DisableIntroMovies=0", "DisableIntroMovies=1") && prep.Plan("ru-ru", null, true).Changes.Count == 0, "Preserve settings and idempotence");
            var restart = new Preparation(game, docs, store, () => false);
            check(restart.Latest() != null, "Recovery after restart");
            restart.Rollback(restart.Latest()!);
            check(original.SequenceEqual(File.ReadAllBytes(ini)), "Byte-exact rollback");
        }
        var audio = prep.Plan(null, "ru-ru", null);
        File.AppendAllText(ini, "; conflict");
        check(Rejected(() => prep.Apply(audio)) && File.ReadAllText(ini).EndsWith("; conflict"), "Stale plan refused");
        File.WriteAllText(ini, initial);
        var busy = new Preparation(game, docs, store, () => true);
        check(Rejected(() => busy.Apply(busy.Plan("ru-ru", null, null))), "Game running");
        using (var locked = File.Open(ini, FileMode.Open, FileAccess.Read, FileShare.Read))
            check(Rejected(() => prep.Apply(prep.Plan("ru-ru", null, null))), "Locked file");
        File.SetAttributes(ini, FileAttributes.ReadOnly);
        check(Rejected(() => prep.Apply(prep.Plan("ru-ru", null, null))), "Read-only file");
        File.SetAttributes(ini, FileAttributes.Normal);
        prep.Apply(prep.Plan(null, "ru-ru", null));
        check(File.ReadAllText(ini) == initial.Replace("VOLanguage=en-us", "VOLanguage=ru-ru"), "Independent voice language");
        var undo = prep.Latest()!;
        var backup = Path.Combine(store, "preparation", undo.Id + ".bak");
        var originalBackup = File.ReadAllBytes(backup);
        File.WriteAllText(backup, "corrupt");
        check(Rejected(() => prep.Rollback(undo)) && File.ReadAllText(ini).Contains("VOLanguage=ru-ru"), "Tampered backup refused");
        File.WriteAllBytes(backup, originalBackup);
        File.AppendAllText(ini, "; externally modified");
        check(Rejected(() => prep.Rollback(undo)), "Rollback conflict");
        foreach (var bad in new[] { "broken", initial + "Locale=ru-ru", initial.Replace("en-us", "bad"), initial + "\0" })
        {
            File.WriteAllText(ini, bad);
            check(Rejected(() => prep.Plan("ru-ru", null, null)), "Malformed INI refused");
        }
        File.WriteAllText(ini, "[Game Options]\nLocale=en-us\nVOLanguage=en-us\n");
        check(Rejected(() => prep.Plan(null, null, true)), "Absent key never created");
        File.WriteAllText(Path.Combine(docs, "Settings", "AddIns.xml"), "<!DOCTYPE foo><foo/>");
        try { prep.Diagnostics(); throw new Exception("DTD accepted"); }
        catch (System.Xml.XmlException) { check(true, "DTD rejected"); }
    }
}
