using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using DaoGuide;

static class PackageTransactionTests
{
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
    static bool Blocked(PackageOutcome o) => o.State == PackageResult.Blocked;
    public static void Run(Action<bool,string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "DaoTxn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var game = Path.Combine(root, "game");
        var docs = Path.Combine(root, "BioWare", "Dragon Age");
        var store = Path.Combine(root, "store");
        var parent = Path.Combine(game, "packages", "core", "override");
        var target = Path.Combine(parent, "PatchFixRuDAO");
        var ini = Path.Combine(docs, "Settings", "DragonAge.ini");
        Directory.CreateDirectory(parent);
        Directory.CreateDirectory(Path.Combine(game, "bin_ship"));
        Directory.CreateDirectory(Path.GetDirectoryName(ini)!);
        Directory.CreateDirectory(store);
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386,
            imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Bit32Machine),
            new MetadataRootBuilder(new MetadataBuilder()), new BlobBuilder());
        var pe = new BlobBuilder(); builder.Serialize(pe);
        File.WriteAllBytes(Path.Combine(game, "bin_ship", "DAOrigins.exe"), pe.ToArray());
        byte[] content = [1,2,3], old = [4,5,6];
        File.WriteAllBytes(ini, old);
        var unrelated = Path.Combine(parent, "unrelated.gda");
        File.WriteAllBytes(unrelated, old);
        var zipPath = Path.Combine(root, "synthetic.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using var f = zip.CreateEntry("assets/sample.gda").Open();
            f.Write(content);
        }
        string zipHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipPath)));
        var profile = new VerifiedArchiveProfile("fix-ru", zipHash, new Dictionary<string,string> { ["assets/sample.gda"] = "dir/sample.gda" });
        bool gameRunning = false;
        var prep = new Preparation(game, docs, store, () => gameRunning);
        var engine = PackageTransaction.ForTests(prep, profile);
        var production = new PackageTransaction(prep);
        var history = Path.Combine(store, "package-transactions");
        check(Blocked(production.Install(zipPath, "fix-ru")) && !Directory.Exists(history), "No production profile cannot install or create journal");
        check(Blocked(PackageTransaction.ForTests(prep, profile with { Sha256 = new string('0',64) }).Install(zipPath, "fix-ru"))
            && !Directory.Exists(history), "Wrong trusted SHA cannot install");
        check(Blocked(engine.Install(zipPath, "fix-multi")), "Unknown or untrusted component blocked");
        byte[] archived = File.ReadAllBytes(zipPath);
        File.WriteAllBytes(zipPath, [1,2,3]);
        check(Blocked(engine.Install(zipPath, "fix-ru")) && !Directory.Exists(history), "Source changed after approved profile is blocked");
        File.WriteAllBytes(zipPath, archived);
        check(Blocked(PackageTransaction.ForTests(prep, profile with { Targets = new Dictionary<string,string> {
            ["assets/sample.gda"] = "../outside.gda" } }).Install(zipPath, "fix-ru")) && !Directory.Exists(history), "Forged mapping cannot target outside component");
        var absentParent = Path.Combine(root, "temporarily-absent-override");
        Directory.Move(parent, absentParent);
        check(Blocked(engine.Install(zipPath, "fix-ru")) && !Directory.Exists(parent), "Missing override parent is never created");
        Directory.Move(absentParent, parent);

        gameRunning = true;
        check(Blocked(engine.Install(zipPath, "fix-ru")) && !Directory.Exists(history), "Running game blocks package transaction");
        gameRunning = false;
        Directory.CreateDirectory(Path.Combine(parent, "PatchFixMultiDAO"));
        check(Blocked(engine.Install(zipPath, "fix-ru")), "Alternative fix blocks install");
        Directory.Delete(Path.Combine(parent, "PatchFixMultiDAO"));
        Directory.CreateDirectory(target);
        check(Blocked(engine.Install(zipPath, "fix-ru")), "Partial component tree blocked");
        Directory.Delete(target);
        var sourceLink = Path.Combine(root, "hardlink.zip");
        if (CreateHardLink(sourceLink, zipPath, IntPtr.Zero))
        {
            check(Blocked(engine.Install(sourceLink, "fix-ru")) && !Directory.Exists(target), "Hard-linked archive blocked");
            File.Delete(sourceLink);
        }
        else Console.WriteLine("SKIP hard-linked archive: Windows filesystem denied link, error " + Marshal.GetLastWin32Error());
        string outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(outside);
        bool hasSymlink = false;
        try { Directory.CreateSymbolicLink(target, outside); hasSymlink = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Console.WriteLine("SKIP target reparse link: " + ex.GetType().Name); }
        if (hasSymlink)
        {
            check(Blocked(engine.Install(zipPath, "fix-ru")) && !Directory.EnumerateFileSystemEntries(outside).Any(), "Reparse target blocked");
            Directory.Delete(target);
        }
        bool held = false;
        var retained = PackageTransaction.ForTests(prep, profile, point =>
        {
            if (point != PackageCheckpoint.BeforeInstallMove) return;
            try { using var forbidden = new FileStream(zipPath, FileMode.Open, FileAccess.Write, FileShare.Read); }
            catch (IOException) { held = true; }
        });

        var installed = retained.Install(zipPath, "fix-ru");
        check(installed.State == PackageResult.Committed && installed.Id != null &&
            File.ReadAllBytes(Path.Combine(target, "dir", "sample.gda")).SequenceEqual(content), "NEW-only stage committed: " + installed.Message);
        check(held, "Original archive retained read-only through staging and commit");
        var targetLink = Path.Combine(root, "hardlink.gda");
        if (CreateHardLink(targetLink, Path.Combine(target, "dir", "sample.gda"), IntPtr.Zero))
        {
            check(Blocked(engine.Rollback(zipPath, "fix-ru", installed.Id!)) && File.Exists(targetLink), "Hard-linked target blocks rollback");
            File.Delete(targetLink);
        }
        else Console.WriteLine("SKIP hard-linked target: Windows filesystem denied link, error " + Marshal.GetLastWin32Error());
        var displaced = Path.Combine(root, "displaced");
        Directory.Move(target, displaced);
        Directory.CreateDirectory(Path.Combine(target, "dir"));
        File.WriteAllBytes(Path.Combine(target, "dir", "sample.gda"), content);
        check(Blocked(engine.Rollback(zipPath, "fix-ru", installed.Id!)), "Identical replacement directory with different identity blocks rollback");
        Directory.Move(target, Path.Combine(root, "replacement"));
        Directory.Move(displaced, target);

        int records = Directory.GetDirectories(history).Length;
        check(engine.Install(zipPath, "fix-ru").State == PackageResult.NoChanges && Directory.GetDirectories(history).Length == records,
            "Identical tree is no-op without new journal");
        var temporarilyAbsentStore = Path.Combine(root, "store-displaced");
        Directory.Move(store, temporarilyAbsentStore);
        check(engine.Install(zipPath, "fix-ru").State == PackageResult.NoChanges && !Directory.Exists(store),
            "An exact tree is NoChanges without creating a missing journal store");
        Directory.Move(temporarilyAbsentStore, store);

        File.WriteAllBytes(Path.Combine(target, "extra.gda"), old);
        check(Blocked(engine.Install(zipPath, "fix-ru")) && Blocked(engine.Rollback(zipPath, "fix-ru", installed.Id!))
            && File.Exists(Path.Combine(target, "extra.gda")), "Extra file blocks install and rollback without deletion");
        File.Delete(Path.Combine(target, "extra.gda"));
        File.WriteAllBytes(Path.Combine(target, "dir", "sample.gda"), old);
        check(Blocked(engine.Rollback(zipPath, "fix-ru", installed.Id!)), "Changed target hash blocks rollback");
        File.WriteAllBytes(Path.Combine(target, "dir", "sample.gda"), content);
        var rolled = engine.Rollback(zipPath, "fix-ru", installed.Id!);
        check(rolled.State == PackageResult.RolledBack && !Directory.Exists(target)
            && File.ReadAllBytes(Path.Combine(history, installed.Id!, "quarantine", "dir", "sample.gda")).SequenceEqual(content),
            "Rollback moves exact entire tree to quarantine");
        check(Blocked(engine.Rollback(zipPath, "fix-ru", installed.Id!)), "Double rollback blocked");
        var interrupted = PackageTransaction.ForTests(prep, profile, point => { if (point == PackageCheckpoint.AfterInstallMove) throw new IOException("synthetic fault"); });
        var failed = interrupted.Install(zipPath, "fix-ru");
        check(failed.State == PackageResult.NeedsRecovery && Directory.Exists(target), "Interrupted install leaves target and recovery evidence");
        check(engine.Recover(zipPath, "fix-ru", failed.Id!).State == PackageResult.Committed, "Exact interrupted install reconciled");
        var interruptedRollback = PackageTransaction.ForTests(prep, profile, point => { if (point == PackageCheckpoint.AfterRollbackMove) throw new IOException("synthetic fault"); });
        check(interruptedRollback.Rollback(zipPath, "fix-ru", failed.Id!).State == PackageResult.NeedsRecovery && !Directory.Exists(target),
            "Interrupted rollback retains quarantine");
        check(engine.Recover(zipPath, "fix-ru", failed.Id!).State == PackageResult.RolledBack, "Exact interrupted rollback reconciled");
        var noJournal = PackageTransaction.ForTests(prep, profile, point =>
        {
            if (point == PackageCheckpoint.BeforeInstallIntent) throw new IOException("synthetic journal failure");
        }).Install(zipPath, "fix-ru");
        check(noJournal.State == PackageResult.NeedsRecovery && noJournal.Id != null && !Directory.Exists(target)
            && !File.Exists(Path.Combine(history, noJournal.Id, "journal.json"))
            && Blocked(engine.Recover(zipPath, "fix-ru", noJournal.Id)), "Failed intent never moves and cannot auto-recover without durable journal");

        var beforeMove = PackageTransaction.ForTests(prep, profile, point => { if (point == PackageCheckpoint.BeforeInstallMove) throw new IOException("synthetic fault"); });
        var missing = beforeMove.Install(zipPath, "fix-ru");
        check(missing.State == PackageResult.NeedsRecovery && !Directory.Exists(target) &&
            engine.Recover(zipPath, "fix-ru", missing.Id!).State == PackageResult.NeedsRecovery,
            "Interrupted before move stays recovery only and never auto-installs");
        var raced = PackageTransaction.ForTests(prep, profile, point =>
        {
            if (point == PackageCheckpoint.BeforeInstallMove)
            {
                Directory.CreateDirectory(target);
                File.WriteAllBytes(Path.Combine(target, "racer.gda"), old);
            }
        }).Install(zipPath, "fix-ru");
        check(raced.State == PackageResult.NeedsRecovery && File.ReadAllBytes(Path.Combine(target, "racer.gda")).SequenceEqual(old),
            "Target created after staging blocks move, preserves unrelated data");
        Directory.Move(target, Path.Combine(root, "race-evidence"));
        var started = PackageTransaction.ForTests(prep, profile, point => { if (point == PackageCheckpoint.BeforeInstallMove) gameRunning = true; })
            .Install(zipPath, "fix-ru");
        gameRunning = false;
        check(started.State == PackageResult.NeedsRecovery && !Directory.Exists(target), "Game started before commit blocks move");
        using (var competing = new FileStream(Path.Combine(history, "package.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            check(Blocked(engine.Install(zipPath, "fix-ru")) && !Directory.Exists(target), "Competing transaction lock blocks install");
        string stage = Path.Combine(history, missing.Id!, "stage");
        Directory.Move(stage, Path.Combine(root, "displaced-stage"));
        Directory.CreateDirectory(Path.Combine(target, "dir"));
        File.WriteAllBytes(Path.Combine(target, "dir", "sample.gda"), content);
        check(engine.Recover(zipPath, "fix-ru", missing.Id!).State == PackageResult.NeedsRecovery
            && Blocked(engine.Rollback(zipPath, "fix-ru", missing.Id!)), "Unrelated identical directory is not recognized as interrupted install");
        Directory.Move(target, Path.Combine(root, "manual-evidence"));
        Directory.Move(Path.Combine(root, "displaced-stage"), stage);

        var knownDirs = Directory.GetDirectories(history).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tamperedBeforeMove = PackageTransaction.ForTests(prep, profile, point =>
        {
            if (point != PackageCheckpoint.BeforeInstallMove) return;
            var newTx = Directory.GetDirectories(history).Single(d => !knownDirs.Contains(d));
            File.AppendAllText(Path.Combine(newTx, "journal.json"), "changed");
        }).Install(zipPath, "fix-ru");
        check(tamperedBeforeMove.State == PackageResult.NeedsRecovery && !Directory.Exists(target), "Tampered durable intent blocks actual move");

        string journal = Path.Combine(history, missing.Id!, "journal.json");
        var envelope = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(journal))!;
        string mac = envelope["Mac"]!.GetValue<string>();
        envelope["Mac"] = (mac[0] == '0' ? "1" : "0") + mac[1..];
        File.WriteAllText(journal, envelope.ToJsonString());
        check(Blocked(engine.Recover(zipPath, "fix-ru", missing.Id!)) && !Directory.Exists(target), "Tampered journal blocked");
        check(Blocked(engine.Recover(zipPath, "fix-ru", "../outside")), "Invalid transaction ID blocked");
        check(File.ReadAllBytes(ini).SequenceEqual(old) && File.ReadAllBytes(unrelated).SequenceEqual(old) && prep.Latest() == null
            && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipPath))) == zipHash, "Unrelated game, INI history and archive unchanged");
    }
}
