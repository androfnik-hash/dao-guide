using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.AccessControl;
using System.Security.Cryptography;
using DaoGuide;

static class MultiProfileTests
{
    static bool Blocked(PackageOutcome o) => o.State == PackageResult.Blocked;
    public static void Run(Action<bool,string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "DaoMulti-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        var docs = Path.Combine(root, "BioWare", "Dragon Age");
        var store = Path.Combine(root, "store");
        var parent = Path.Combine(docs, "packages", "core", "override");
        var target = Path.Combine(parent, MultiProfile.Name);
        Directory.CreateDirectory(parent);
        Directory.CreateDirectory(Path.Combine(game, "packages", "core", "override"));
        Directory.CreateDirectory(Path.Combine(game, "bin_ship"));
        Directory.CreateDirectory(store);
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386,
            imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Bit32Machine),
            new MetadataRootBuilder(new MetadataBuilder()), new BlobBuilder());
        var pe = new BlobBuilder(); builder.Serialize(pe);
        File.WriteAllBytes(Path.Combine(game, "bin_ship", "DAOrigins.exe"), pe.ToArray());
        var prep = new Preparation(game, docs, store, () => false);
        var rar = Path.Combine(root, "fixture.rar");
        byte[] rarBytes = [0x52,0x61,0x72,0x21,0x1a,0x07,0x00,0x42];
        File.WriteAllBytes(rar, rarBytes);
        var extracted = Path.Combine(root, "extracted", MultiProfile.Name);
        Directory.CreateDirectory(extracted);
        var entries = new List<ReviewedErf>();
        int i = 0;
        foreach (var name in new[] { "base.erf", "module_1.erf", "module_2.erf", "module_3.erf" })
        {
            byte[] data = [0x45,0,0x52,0,0x46,0,0x20,0,0x56,0,0x32,0,(byte)++i];
            File.WriteAllBytes(Path.Combine(extracted, name), data);
            entries.Add(new(name, data.Length, Convert.ToHexString(SHA256.HashData(data)), name != "module_3.erf"));
        }
        var profile = new ReviewedRarProfile(Convert.ToHexString(SHA256.HashData(rarBytes)), rarBytes.Length, entries);
        var engine = PackageTransaction.ForFolderTests(prep, profile);
        check(new PackageTransaction(prep).PreviewFolder(rar, extracted).State == PackageResult.Blocked,
            "Production Multi profile refuses synthetic RAR");
        var preview = engine.PreviewFolder(rar, extracted);
        check(preview.State == PackageResult.Prepared && preview.Target == target && preview.Files.Count == 4 && !Directory.Exists(target)
            && !Directory.Exists(Path.Combine(store, "package-transactions")), "Verified folder preview fixed Documents target and read-only");
        File.WriteAllText(Path.Combine(extracted, "extra.erf"), "extra");
        check(engine.PreviewFolder(rar, extracted).State == PackageResult.Blocked, "Extra source file rejected");
        File.Delete(Path.Combine(extracted, "extra.erf"));
        var optional = Path.Combine(extracted, "module_3.erf");
        var originalOptional = File.ReadAllBytes(optional);
        File.Delete(optional);
        check(engine.PreviewFolder(rar, extracted).State == PackageResult.Blocked, "Missing optional source still rejected");
        File.WriteAllBytes(optional, originalOptional);
        var first = Path.Combine(extracted, "base.erf");
        var original = File.ReadAllBytes(first);
        File.WriteAllBytes(first, rarBytes);
        check(engine.PreviewFolder(rar, extracted).State == PackageResult.Blocked, "Wrong ERF content rejected");
        File.WriteAllBytes(first, original);
        var ru = Path.Combine(game, "packages", "core", "override", "PatchFixRuDAO");
        Directory.CreateDirectory(ru);
        check(Blocked(engine.Install(rar, "fix-multi", extracted)), "Game-side RU conflict blocks Multi");
        Directory.Delete(ru);
        ru = Path.Combine(parent, "PatchFixRuDAO");
        Directory.CreateDirectory(ru);
        check(Blocked(engine.Install(rar, "fix-multi", extracted)), "Documents-side RU conflict blocks Multi");
        Directory.Delete(ru);
        var install = engine.Install(rar, "fix-multi", extracted);
        check(install.State == PackageResult.Committed && Directory.GetFiles(target).Select(Path.GetFileName)
            .OrderBy(x => x).SequenceEqual(new[] { "base.erf", "module_1.erf", "module_2.erf" }),
            "Multi installs exactly 3 ERFs, excludes optional balance module");
        check(!Directory.Exists(Path.Combine(game, "packages", "core", "override", MultiProfile.Name)), "No game override copy created");
        string installedFile = Path.Combine(target, "base.erf");
        string oldFile = Path.Combine(root, "original-base.erf");
        File.Move(installedFile, oldFile);
        File.Copy(oldFile, installedFile);
        check(Blocked(engine.Rollback(rar, "fix-multi", install.Id!, extracted)), "Same bytes new file identity blocks rollback");
        File.Delete(installedFile);
        File.Move(oldFile, installedFile);
        if (OperatingSystem.IsWindows())
        {
            foreach (var path in new[] { installedFile, target })
            {
                string ads = path + ":dao-test-extra";
                try { File.WriteAllText(ads, "test"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                { Console.WriteLine("SKIP ADS creation: " + ex.GetType().Name); continue; }
                check(Blocked(engine.Rollback(rar, "fix-multi", install.Id!, extracted)) && File.ReadAllText(ads) == "test",
                    "Named NTFS stream blocks rollback, preserved: " + (path == target ? "directory" : "file"));
                File.Delete(ads);
            }
            var info = new FileInfo(installedFile);
            FileSecurity initial = info.GetAccessControl(AccessControlSections.Access);
            var changed = new FileSecurity();
            changed.SetSecurityDescriptorBinaryForm(initial.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
            changed.SetAccessRuleProtection(!initial.AreAccessRulesProtected, true);
            info.SetAccessControl(changed);
            check(Blocked(engine.Rollback(rar, "fix-multi", install.Id!, extracted)), "Changed file DACL blocks rollback");
            info.SetAccessControl(initial);
            // Restored DACL may serialize differently; retain this modified synthetic tree as evidence.
            Directory.Move(target, Path.Combine(root, "acl-evidence"));
            install = engine.Install(rar, "fix-multi", extracted);
            check(install.State == PackageResult.Committed, "Clean new install after retaining ACL test evidence");
        }
        check(engine.Rollback(rar, "fix-multi", install.Id!, extracted).State == PackageResult.RolledBack
            && !Directory.Exists(target), "Exact Multi rollback moves verified folder to quarantine");
        check(File.ReadAllBytes(rar).SequenceEqual(rarBytes) && File.ReadAllBytes(optional).SequenceEqual(originalOptional),
            "Original RAR and optional source unchanged");

        string? actualRar = Environment.GetEnvironmentVariable("DAO_TEST_OFFICIAL_RAR");
        string? actualFolder = Environment.GetEnvironmentVariable("DAO_TEST_OFFICIAL_FOLDER");
        if (!string.IsNullOrEmpty(actualRar) && !string.IsNullOrEmpty(actualFolder))
        {
            var official = new PackageTransaction(prep);
            var realPreview = official.PreviewFolder(actualRar, actualFolder);
            check(realPreview.State == PackageResult.Prepared && realPreview.Target == target && realPreview.Files.Count == 4,
                "Official user-provided RAR and extracted inventory verified against built-in profile: " + realPreview.Message);
            var real = official.Install(actualRar, "fix-multi", actualFolder);
            check(real.State == PackageResult.Committed &&
                MultiProfile.Official.Files.Where(f => f.Install).All(f =>
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(target, f.Name)))) == f.Sha256)
                && Directory.GetFiles(target).Length == 3 && !File.Exists(Path.Combine(target, "module_3.erf")),
                "Official 3 ERFs copied only to synthetic Documents target: " + real.Message);
            check(official.Rollback(actualRar, "fix-multi", real.Id!, actualFolder).State == PackageResult.RolledBack && !Directory.Exists(target),
                "Official package synthetic rollback succeeded");
        }
        else Console.WriteLine("SKIP official user archive integration: not provided to this runner");
    }
}
