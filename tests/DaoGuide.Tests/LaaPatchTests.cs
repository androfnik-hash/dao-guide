using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using DaoGuide;

static class LaaPatchTests
{
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr reserved);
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
        var plan = service.Preview();
        check(!plan.AlreadyEnabled && plan.OriginalSha256 == Hash(original) && plan.Path == exe
            && File.ReadAllBytes(exe).SequenceEqual(original) && !Directory.Exists(store), "LAA read-only preview and original hash");
        var outcome = service.Apply(plan);
        check(outcome.State == PackageResult.Committed && outcome.Id != null, "LAA exact synthetic patch is committed");
        var patched = File.ReadAllBytes(exe);
        int pe = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(0x3c));
        int offset = pe + 22;
        check(original.Length == patched.Length && patched[offset] == (original[offset] | 0x20)
            && original.Zip(patched).Count(p => p.First != p.Second) == 1
            && Hash(patched) == plan.PatchedSha256, "LAA changes exactly one bit and one byte");
        check(service.Preview().AlreadyEnabled && service.Apply(service.Preview()).State == PackageResult.NoChanges, "LAA already enabled is no-op");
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
        // Cleanup is intentionally left to the test harness; no real game path is ever accessed.
    }
}