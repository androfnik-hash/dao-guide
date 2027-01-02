using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.AccessControl;
using System.Security.Principal;
using DaoGuide;

static class LaaPatchTests
{
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr reserved);
    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string longPath, StringBuilder shortPath, uint capacity);
    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string device, StringBuilder target, uint capacity);
    [DllImport("kernel32.dll", EntryPoint = "DefineDosDeviceW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DefineDosDevice(uint flags, string device, string target);
    static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
    }

    static byte[] Fixture(bool enabled = false)
    {
        var flags = Characteristics.ExecutableImage | Characteristics.Bit32Machine;
        if (enabled) flags |= Characteristics.LargeAddressAware;
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386, imageCharacteristics: flags),
            new MetadataRootBuilder(new MetadataBuilder()), new BlobBuilder());
        var file = new BlobBuilder();
        builder.Serialize(file);
        var bytes = file.ToArray();
        int pe = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x3c));
        // A synthetic PE32 fixture with no managed directory; never executed.
        bytes.AsSpan(pe + 24 + 96 + 14 * 8, 8).Clear();
        return bytes;
    }

    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static void Run(Action<bool,string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        PreparedPackagesBootstrapTests.Run(check);
        var root = Path.Combine(Path.GetTempPath(), "DaoLaa-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game");
        var docs = Path.Combine(root, "BioWare", "Dragon Age");
        var store = Path.Combine(root, "appdata");
        var exe = Path.Combine(game, "bin_ship", "DAOrigins.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        Directory.CreateDirectory(Path.Combine(game, "packages", "core"));
        Directory.CreateDirectory(docs);
        var original = Fixture();
        File.WriteAllBytes(exe, original);
        var prep = new Preparation(game, docs, store, () => false);
        var service = new LaaPatch(prep);
        check(service.List().Count == 0 && !Directory.Exists(store)
            && service.Inspect(Guid.NewGuid().ToString("N")).State == PackageResult.NeedsRecovery
            && !Directory.Exists(store), "LAA empty recovery inspection never creates journal files");
        var desktop = Path.Combine(root, "Desktop");
        Directory.CreateDirectory(desktop);
        var shortcutPath = Path.Combine(desktop, "Dragon Age Origins (4GB).lnk");
        check(!GameDesktopShortcut.Create(prep, desktop).Success && !File.Exists(shortcutPath), "4GB shortcut refused before verified patch");
        var plan = service.Preview();
        check(!plan.AlreadyEnabled && plan.OriginalSha256 == Hash(original) && plan.Path == exe
            && File.ReadAllBytes(exe).SequenceEqual(original) && !Directory.Exists(store), "LAA read-only preview and original hash");
        var outcome = service.Apply(plan);
        // On CI do not include arbitrary exception/path text; the fixed diagnostic suffix is safe.
        string diagnostic = outcome.Message;
        int marker = diagnostic.IndexOf("[LAA:", StringComparison.Ordinal);
        int close = marker < 0 ? -1 : diagnostic.IndexOf(']', marker);
        string safeCode = marker >= 0 && close > marker ? diagnostic[marker..(close + 1)] : "no-checkpoint";
        check(outcome.State == PackageResult.Committed && outcome.Id != null,
            "LAA exact synthetic patch is committed (state=" + outcome.State + ", " + safeCode + ")");
        var patched = File.ReadAllBytes(exe);
        int pe = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(0x3c));
        int offset = pe + 22;
        check(original.Length == patched.Length && patched[offset] == (original[offset] | 0x20)
            && original.Zip(patched).Count(p => p.First != p.Second) == 1
            && Hash(patched) == plan.PatchedSha256, "LAA changes exactly one bit and one byte");
        check(service.Preview().AlreadyEnabled && service.Apply(service.Preview()).State == PackageResult.NoChanges, "LAA already enabled is no-op");
        check(GameDesktopShortcut.Create(prep, desktop).Success && GameDesktopShortcut.Create(prep, desktop).Success,
            "4GB shortcut creation is idempotent after patch");
        check(DesktopShortcut.Matches(shortcutPath, exe, "DAO Guide: 4GB game shortcut"), "4GB shortcut points to exact executable");
        File.Delete(shortcutPath);
        File.WriteAllText(shortcutPath, "unrelated");
        check(!GameDesktopShortcut.Create(prep, desktop).Success && File.ReadAllText(shortcutPath) == "unrelated", "Unrelated desktop shortcut preserved");
        File.Delete(shortcutPath);
        var appFolder = Path.Combine(root, "app"); Directory.CreateDirectory(appFolder);
        var appExe = Path.Combine(appFolder, "DaoGuide.exe"); File.WriteAllBytes(appExe, original);
        var appLink = Path.Combine(desktop, "DAO Guide.lnk");
        File.WriteAllText(appLink, "unrelated"); DesktopShortcut.RemoveApp(appFolder, desktop);
        check(File.ReadAllText(appLink) == "unrelated", "Setup uninstall preserves unrelated desktop link");
        File.Delete(appLink);
        check(DesktopShortcut.Create(desktop, "DAO Guide.lnk", appExe, "DAO Guide: application shortcut").Success,
            "Setup creates own exact desktop link");
        DesktopShortcut.RemoveApp(appFolder, desktop);
        check(!File.Exists(appLink), "Setup uninstall removes own desktop link");
        File.WriteAllBytes(exe, patched.Concat(new byte[]{1}).ToArray());
        check(service.Rollback(outcome.Id!).State == PackageResult.Blocked, "LAA changed target blocks rollback");
        File.WriteAllBytes(exe, patched);
        // File contents are restored, but an external write may change evidence: rollback must not corrupt.
        var rollback = service.Rollback(outcome.Id!);
        check(rollback.State == PackageResult.RolledBack && File.ReadAllBytes(exe).SequenceEqual(original),
            "LAA rollback restores exact original bytes");
        check(service.Rollback(outcome.Id!).State == PackageResult.Blocked, "LAA double rollback blocked");

        File.WriteAllBytes(exe, original);
        var stale = service.Preview();
        var different = (byte[])original.Clone(); different[^1] ^= 1;
        File.WriteAllBytes(exe, different);
        check(service.Apply(stale).State == PackageResult.Blocked && File.ReadAllBytes(exe).SequenceEqual(different), "LAA stale preview blocks patch");
        File.WriteAllBytes(exe, original);
        var readOnly = service.Preview();
        File.SetAttributes(exe, File.GetAttributes(exe) | FileAttributes.ReadOnly);
        check(service.Apply(readOnly).State == PackageResult.Blocked, "LAA read-only target refuses replacement");
        File.SetAttributes(exe, File.GetAttributes(exe) & ~FileAttributes.ReadOnly);
        var beforeIdentity = service.Preview();
        File.Move(exe, Path.Combine(root, "former.exe"));
        File.WriteAllBytes(exe, original);
        check(service.Apply(beforeIdentity).State == PackageResult.Blocked, "LAA stale object identity blocks replacement");
        var live = new LaaPatch(new Preparation(game, docs, store, () => true));
        check(live.Apply(plan).State == PackageResult.Blocked, "LAA running game blocks patch");

        var signed = (byte[])original.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(pe + 24 + 96 + 4 * 8), signed.Length);
        BinaryPrimitives.WriteInt32LittleEndian(signed.AsSpan(pe + 24 + 96 + 4 * 8 + 4), 8);
        File.WriteAllBytes(exe, signed);
        check(Rejected(() => service.Preview()), "LAA certificate directory blocks any patch");
        var invalid = (byte[])original.Clone(); invalid[pe] = 0;
        File.WriteAllBytes(exe, invalid);
        check(Rejected(() => service.Preview()), "LAA malformed PE refused");
        File.WriteAllBytes(exe, original);
        var wrong = plan with { Path = Path.Combine(root, "other.exe") };
        check(service.Apply(wrong).State == PackageResult.Blocked, "LAA cannot accept an alternate executable path");
        var amd64 = (byte[])original.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(amd64.AsSpan(pe + 4), 0x8664);
        File.WriteAllBytes(exe, amd64);
        check(Rejected(() => service.Preview()), "LAA refuses non-x86 executable");
        File.WriteAllBytes(exe, original);
        var second = service.Apply(service.Preview());
        check(second.State == PackageResult.Committed && second.Id != null, "LAA can install after verified rollback");
        string backup = Path.Combine(root, ".DaoGuide-LAA-" + second.Id, "original.bin");
        File.WriteAllBytes(backup, different);
        check(service.Rollback(second.Id!).State == PackageResult.Blocked
            && Hash(File.ReadAllBytes(exe)) == Hash(patched), "LAA corrupted backup blocks rollback without changing game");
        string journal = Path.Combine(store, "laa-transactions", second.Id + ".json");
        File.WriteAllText(journal, """{"Data":"bad","Mac":"invalid"}""");
        check(service.Rollback(second.Id!).State == PackageResult.Blocked, "LAA invalid journal HMAC or format refused");
        var link = Path.Combine(root, "hardlink.exe");
        check(CreateHardLinkW(link, exe, IntPtr.Zero), "LAA test fixture hardlink created");
        check(Rejected(() => service.Preview()), "LAA refuses hard-linked executable");
        File.Delete(link);
        var finalFile = Path.Combine(root, "last.exe");
        File.Move(exe, finalFile);
        try
        {
            try { File.CreateSymbolicLink(exe, finalFile); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            { Console.WriteLine("SKIP LAA symlink fixture: " + ex.GetType().Name); }
            if (File.Exists(exe))
            {
                check(Rejected(() => service.Preview()), "LAA refuses reparse target");
                File.Delete(exe);
            }
        }
        finally { File.Move(finalFile, exe); }
        File.WriteAllText(exe + ":alternate", "ADS fixture");
        check(Rejected(() => service.Preview()), "LAA refuses named NTFS streams");
        // Independent transaction fixtures for each crash checkpoint.
        void RecoveryFixture(LaaCheckpoint cut, bool rollbackCut, bool afterMove, bool between = false)
        {
            string sub = Path.Combine(root, cut.ToString());
            string g = Path.Combine(sub, "game"), d = Path.Combine(sub, "BioWare", "Dragon Age"),
                st = Path.Combine(sub, "store"), x = Path.Combine(g, "bin_ship", "DAOrigins.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(x)!);
            Directory.CreateDirectory(Path.Combine(g, "packages", "core"));
            Directory.CreateDirectory(d);
            File.WriteAllBytes(x, original);
            var p = new Preparation(g, d, st, () => false);
            var stable = new LaaPatch(p);
            var interrupted = LaaPatch.ForTests(p, cp => { if (cp == cut) throw new IOException("Synthetic interruption"); });
            var first = rollbackCut ? stable.Apply(stable.Preview()) : interrupted.Apply(interrupted.Preview());
            var result = rollbackCut ? interrupted.Rollback(first.Id!) : first;
            check(result.State == PackageResult.NeedsRecovery && result.Id != null, "LAA interrupted intent: " + cut);
            string id = result.Id!;
            if (between)
                stable = new LaaPatch(Preparation.ForLaaRecovery(g, d, st, () => false));
            string intentPath = Path.Combine(st, "laa-transactions", id + ".json");
            byte[] intentBytes = File.ReadAllBytes(intentPath);
            var state = stable.Inspect(id);
            var listed = stable.List();
            var expected = between ? PackageResult.NeedsRecovery : rollbackCut ? (afterMove ? PackageResult.RolledBack : PackageResult.Committed)
                : (afterMove ? PackageResult.Committed : PackageResult.Prepared);
            bool canRollback = expected == PackageResult.Committed || between;
            check(state.State == expected && state.CanRollback == canRollback
                && listed.Count == 1 && listed[0] == state, "LAA journal reconciled read-only: " + cut);
            var expectedBytes = rollbackCut ? (afterMove ? original : patched) : (afterMove ? patched : original);
            check((between ? !File.Exists(x) : File.ReadAllBytes(x).SequenceEqual(expectedBytes)) && intentBytes.SequenceEqual(File.ReadAllBytes(intentPath)),
                "LAA reconciliation did not move files or rewrite journal: " + cut);
            if (canRollback)
            {
                check(stable.Rollback(id).State == PackageResult.RolledBack
                    && File.ReadAllBytes(x).SequenceEqual(original), "LAA explicit rollback after reconciliation: " + cut);
            }
            else
                check(stable.Rollback(id).State == PackageResult.Blocked, "LAA uncommitted/rolled back cannot rollback: " + cut);
        }
        RecoveryFixture(LaaCheckpoint.BeforeApplyReplace, false, false);
        RecoveryFixture(LaaCheckpoint.AfterApplyReplace, false, true);
        RecoveryFixture(LaaCheckpoint.BetweenApplyMoves, false, false, between: true);
        RecoveryFixture(LaaCheckpoint.BeforeRollbackReplace, true, false);
        RecoveryFixture(LaaCheckpoint.AfterRollbackReplace, true, true);
        RecoveryFixture(LaaCheckpoint.BetweenRollbackMoves, true, false, between: true);
        var aliasGame = Path.Combine(root, "A Long Directory For Alias Testing");
        var aliasExe = Path.Combine(aliasGame, "bin_ship", "DAOrigins.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(aliasExe)!);
        Directory.CreateDirectory(Path.Combine(aliasGame, "packages", "core"));
        File.WriteAllBytes(aliasExe, original);
        var shortPath = new StringBuilder(1024);
        uint shortLength = GetShortPathName(aliasGame, shortPath, (uint)shortPath.Capacity);
        if (shortLength > 0 && shortLength < shortPath.Capacity
            && !string.Equals(shortPath.ToString(), aliasGame, StringComparison.OrdinalIgnoreCase))
        {
            var alias = new LaaPatch(new Preparation(shortPath.ToString(), docs, store, () => false));
            bool rejectedOrCanonical = Rejected(() => alias.Preview());
            if (!rejectedOrCanonical)
                rejectedOrCanonical = string.Equals(alias.Preview().Path, aliasExe, StringComparison.OrdinalIgnoreCase);
            check(rejectedOrCanonical, "LAA 8.3 input is rejected or resolves to verified canonical long path");
        }
        else Console.WriteLine("SKIP LAA 8.3 fixture: short names disabled");
        // Crash after apply, then drift: both reconciliation and explicit rollback must refuse.
        string drift = Path.Combine(root, "drift");
        string dg = Path.Combine(drift, "game"), dd = Path.Combine(drift, "BioWare", "Dragon Age"),
            ds = Path.Combine(drift, "store"), dx = Path.Combine(dg, "bin_ship", "DAOrigins.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(dx)!);
        Directory.CreateDirectory(Path.Combine(dg, "packages", "core"));
        Directory.CreateDirectory(dd);
        File.WriteAllBytes(dx, original);
        var dp = new Preparation(dg, dd, ds, () => false);
        var interruptedDrift = LaaPatch.ForTests(dp, cp =>
        { if (cp == LaaCheckpoint.AfterApplyReplace) throw new IOException("Synthetic interruption"); });
        var dr = interruptedDrift.Apply(interruptedDrift.Preview());
        check(dr.State == PackageResult.NeedsRecovery && dr.Id != null, "LAA drift fixture leaves durable intent");
        var stableDrift = new LaaPatch(dp);
        string db = Path.Combine(drift, ".DaoGuide-LAA-" + dr.Id, "original.bin");
        File.SetAttributes(db, File.GetAttributes(db) | FileAttributes.Hidden);
        check(stableDrift.Inspect(dr.Id!).State == PackageResult.NeedsRecovery
            && stableDrift.Rollback(dr.Id!).State == PackageResult.Blocked, "LAA after-crash changed backup metadata blocks rollback");
        File.SetAttributes(db, File.GetAttributes(db) & ~FileAttributes.Hidden);
        File.WriteAllBytes(dx, original);
        check(stableDrift.Inspect(dr.Id!).State == PackageResult.NeedsRecovery
            && stableDrift.Rollback(dr.Id!).State == PackageResult.Blocked, "LAA after-crash target content drift blocks rollback");
        File.WriteAllBytes(dx, patched);
        File.WriteAllBytes(db, different);
        var blocked = stableDrift.Inspect(dr.Id!);
        check(blocked.State == PackageResult.NeedsRecovery && !blocked.CanRollback
            && stableDrift.Rollback(dr.Id!).State == PackageResult.Blocked
            && File.ReadAllBytes(dx).SequenceEqual(patched), "LAA after-crash backup drift prevents reconciliation or rollback");
        File.WriteAllBytes(db, original);
        var expectedBackup = File.ReadAllBytes(db);
        var replacement = Path.Combine(drift, "replacement.bin");
        File.WriteAllBytes(replacement, expectedBackup);
        File.Move(db, Path.Combine(drift, "old-backup.bin"));
        File.Move(replacement, db);
        check(stableDrift.Inspect(dr.Id!).State == PackageResult.NeedsRecovery
            && stableDrift.Rollback(dr.Id!).State == PackageResult.Blocked, "LAA same-byte backup replacement identity is ambiguous");
        string nestedDocs = Path.Combine(aliasGame, "BioWare", "Dragon Age");
        Directory.CreateDirectory(nestedDocs);
        check(Rejected(() => new LaaPatch(new Preparation(aliasGame, nestedDocs, store, () => false)).Preview()),
            "LAA rejects canonical game/Documents overlap");
        check(Rejected(() => new LaaPatch(new Preparation(aliasGame, docs, Path.Combine(aliasGame, "new-store"), () => false)).Preview()),
            "LAA rejects canonical game/store overlap even when store absent");

        // A temporary test-only DOS-device alias (SUBST equivalent); never change an existing mapping.
        string? device = null;
        for (char letter = 'Z'; letter >= 'U'; letter--)
        {
            string candidate = letter + ":";
            if (QueryDosDevice(candidate, new StringBuilder(1024), 1024) == 0 && Marshal.GetLastWin32Error() == 2)
            { device = candidate; break; }
        }
        string rawMapping = @"\??\" + root;
        if (device == null || !DefineDosDevice(1u | 8u, device, rawMapping))
            Console.WriteLine("SKIP LAA SUBST fixture: local alias unavailable");
        else
        {
            try
            {
                string mappedStore = device + "\\" + Path.GetFileName(aliasGame) + "\\not-created-store";
                // Preparation itself should recognize the fixed volume and valid PE; the LAA guard must
                // detect the physical overlap despite a distinct drive name.
                var mappedPrep = new Preparation(aliasGame, docs, mappedStore, () => false);
                bool physicallyBlocked = false;
                try { _ = new LaaPatch(mappedPrep).Preview(); }
                catch (InvalidDataException ex) { physicallyBlocked = ex.Message.Contains("Физические папки", StringComparison.Ordinal); }
                check(physicallyBlocked, "LAA canonical guard rejects hidden overlap through temporary SUBST drive");
                check(!Directory.Exists(Path.Combine(aliasGame, "not-created-store")), "LAA SUBST check creates no store");
            }
            finally
            {
                // EXACT_MATCH_ON_REMOVE | REMOVE_DEFINITION | RAW_TARGET_PATH | NO_BROADCAST_SYSTEM.
                if (!DefineDosDevice(1u | 2u | 4u | 8u, device, rawMapping))
                    throw new IOException("Unable to remove the exact temporary LAA test mapping.");
            }
        }
        if (OperatingSystem.IsWindows())
        {
            string aclRoot = Path.Combine(root, "acl"), ag = Path.Combine(aclRoot, "game"), ad = Path.Combine(aclRoot, "BioWare", "Dragon Age"),
                ast = Path.Combine(aclRoot, "store"), ax = Path.Combine(ag, "bin_ship", "DAOrigins.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(ax)!);
            Directory.CreateDirectory(Path.Combine(ag, "packages", "core"));
            Directory.CreateDirectory(ad);
            File.WriteAllBytes(ax, original);
            var info = new FileInfo(ax);
            var acl = info.GetAccessControl(AccessControlSections.Access);
            acl.SetAccessRuleProtection(true, true); // Distinct from the inherited staging default.
            info.SetAccessControl(acl);
            check(info.GetAccessControl(AccessControlSections.Access).AreAccessRulesProtected,
                "LAA test fixture has protected DACL");
            string originalSecurity = LaaSecurity.Fingerprint(ax);
            var aclService = new LaaPatch(new Preparation(ag, ad, ast, () => false));
            var aclInstall = aclService.Apply(aclService.Preview());
            check(aclInstall.State == PackageResult.Committed && aclInstall.Id != null,
                "LAA replaces protected ACL fixture without weakening permissions");
            check(LaaSecurity.Fingerprint(ax) == originalSecurity, "LAA preserves original owner/group/DACL semantics");
            check(aclService.Inspect(aclInstall.Id!).State == PackageResult.Committed,
                "LAA protected ACL recovery verified");
            check(aclService.Rollback(aclInstall.Id!).State == PackageResult.RolledBack
                && LaaSecurity.Fingerprint(ax) == originalSecurity && File.ReadAllBytes(ax).SequenceEqual(original),
                "LAA rollback preserves protected DACL semantics");
            var changedInstall = aclService.Apply(aclService.Preview());
            check(changedInstall.State == PackageResult.Committed && changedInstall.Id != null,
                "LAA second protected ACL fixture patch succeeds");
            var changedAcl = info.GetAccessControl(AccessControlSections.Access);
            changedAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.AnonymousSid, null),
                FileSystemRights.WriteData, AccessControlType.Deny));
            info.SetAccessControl(changedAcl);
            check(LaaSecurity.Fingerprint(ax) != originalSecurity
                && aclService.Inspect(changedInstall.Id!).State == PackageResult.NeedsRecovery
                && aclService.Rollback(changedInstall.Id!).State == PackageResult.Blocked,
                "LAA semantic ACE mask/type change remains blocked");
        }
        string raceRoot = Path.Combine(root, "race"), raceGame = Path.Combine(raceRoot, "game"),
            raceDocs = Path.Combine(raceRoot, "BioWare", "Dragon Age"), raceStore = Path.Combine(raceRoot, "store"),
            raceExe = Path.Combine(raceGame, "bin_ship", "DAOrigins.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(raceExe)!);
        Directory.CreateDirectory(Path.Combine(raceGame, "packages", "core"));
        Directory.CreateDirectory(raceDocs);
        File.WriteAllBytes(raceExe, original);
        var racePrep = new Preparation(raceGame, raceDocs, raceStore, () => false);
        var race = LaaPatch.ForTests(racePrep, checkpoint =>
        {
            if (checkpoint == LaaCheckpoint.BetweenApplyMoves)
                using (var competing = new FileStream(raceExe, FileMode.CreateNew, FileAccess.Write)) competing.Write(different);
        });
        var raceResult = race.Apply(race.Preview());
        check(raceResult.State == PackageResult.NeedsRecovery && raceResult.Id != null,
            "LAA concurrent target creation leaves authenticated recovery");
        check(File.ReadAllBytes(raceExe).SequenceEqual(different)
            && new LaaPatch(racePrep).Inspect(raceResult.Id!).CanRollback == false
            && new LaaPatch(racePrep).Rollback(raceResult.Id!).State == PackageResult.Blocked,
            "LAA competing target preserved, no overwrite or rollback");
        check(File.ReadAllBytes(Path.Combine(raceRoot, ".DaoGuide-LAA-" + raceResult.Id, "displaced.bin")).SequenceEqual(original),
            "LAA displaced original retained after target conflict");
        string cancelRoot = Path.Combine(root, "cancel-race"), cancelGame = Path.Combine(cancelRoot, "game"),
            cancelDocs = Path.Combine(cancelRoot, "BioWare", "Dragon Age"), cancelStore = Path.Combine(cancelRoot, "store"),
            cancelExe = Path.Combine(cancelGame, "bin_ship", "DAOrigins.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(cancelExe)!);
        Directory.CreateDirectory(Path.Combine(cancelGame, "packages", "core"));
        Directory.CreateDirectory(cancelDocs);
        File.WriteAllBytes(cancelExe, original);
        var cancelPrep = new Preparation(cancelGame, cancelDocs, cancelStore, () => false);
        var cancelInterrupted = LaaPatch.ForTests(cancelPrep, checkpoint =>
        {
            if (checkpoint == LaaCheckpoint.BetweenApplyMoves) throw new IOException("Synthetic interruption");
        });
        var cancelResult = cancelInterrupted.Apply(cancelInterrupted.Preview());
        check(cancelResult.State == PackageResult.NeedsRecovery && cancelResult.Id != null && !File.Exists(cancelExe),
            "LAA cancel race fixture authentic missing target");
        var cancelRecovery = Preparation.ForLaaRecovery(cancelGame, cancelDocs, cancelStore, () => false);
        string displacedOld = Path.Combine(cancelRoot, ".DaoGuide-LAA-" + cancelResult.Id, "displaced.bin"),
            heldOriginal = displacedOld + ".held";
        var substitute = LaaPatch.ForTests(cancelRecovery, checkpoint =>
        {
            if (checkpoint != LaaCheckpoint.BeforeCancelMove) return;
            File.Move(displacedOld, heldOriginal);
            File.Copy(heldOriginal, displacedOld);
        });
        var cancelBlocked = substitute.Rollback(cancelResult.Id!);
        check(cancelBlocked.State == PackageResult.NeedsRecovery && !File.Exists(cancelExe)
            && File.ReadAllBytes(heldOriginal).SequenceEqual(original) && File.ReadAllBytes(displacedOld).SequenceEqual(original),
            "LAA substituted same-byte displaced source never moves into game during cancellation");
        // Cleanup is intentionally left to the test harness; no real game path is ever accessed.
    }
}