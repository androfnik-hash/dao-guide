using System.IO.Compression;
using System.Security.Cryptography;
using DaoGuide;

static class ArchivePreviewTests
{
    static bool Reject(Action action)
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
    }

    public static void Run(Action<bool,string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "DaoPreview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var game = Path.Combine(root, "game");
        var target = Path.Combine(game, "packages", "core", "override", "PatchFixRuDAO");
        Directory.CreateDirectory(target);
        string Zip(params (string Name, byte[] Data, int Attributes)[] entries)
        {
            var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (name, data, attrs) in entries)
            {
                var e = zip.CreateEntry(name);
                e.ExternalAttributes = attrs;
                using var output = e.Open();
                output.Write(data);
            }
            return path;
        }

        byte[] content = [1,2,3], old = [4,5,6];
        string archive = Zip(("assets/data.gda", content, 0), ("assets/other.gda", old, 0));
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
        var preview = ArchiveInspector.Inspect(archive, "fix-ru", game);
        check(!preview.VerifiedProfile && preview.Entries.Count == 2 && preview.Entries.All(e => e.Target == null && e.Status == ArchiveEntryStatus.Unverified)
            && preview.ArchiveSha256 == hash, "Unknown archive shows hash and entries but no target plan");
        var map = new Dictionary<string,string> { ["assets/data.gda"] = "data.gda", ["assets/other.gda"] = "other.gda" };
        var manifest = new VerifiedArchiveProfile("fix-ru", hash, map);
        File.WriteAllBytes(Path.Combine(target, "other.gda"), old);
        preview = ArchiveInspector.Inspect(archive, "fix-ru", game, manifest);
        check(preview.VerifiedProfile && preview.Entries.Single(e => e.Name.EndsWith("data.gda")).Status == ArchiveEntryStatus.New
            && preview.Entries.Single(e => e.Name.EndsWith("other.gda")).Status == ArchiveEntryStatus.Identical, "Exact synthetic trusted profile maps under fixed scope");
        File.WriteAllBytes(Path.Combine(target, "other.gda"), content);
        check(ArchiveInspector.Inspect(archive, "fix-ru", game, manifest).Entries.Single(e => e.Name.EndsWith("other.gda")).Status == ArchiveEntryStatus.Conflict,
            "Target conflict is previewed only");
        var wrongHash = manifest with { Sha256 = new string('0', 64) };
        check(!ArchiveInspector.Inspect(archive, "fix-ru", game, wrongHash).VerifiedProfile, "Hash mismatch leaves targets unknown");
        check(Reject(() => ArchiveInspector.Inspect(archive, "unknown", game))
            && Reject(() => ArchiveInspector.Inspect(archive, "dlc", game)), "Unpermitted component refused");
        check(Reject(() => ArchiveInspector.Inspect(archive, "fix-multi", game, manifest with { ComponentId = "fix-multi" })), "Unpermitted trusted scope refused");
        check(Reject(() => ArchiveInspector.Inspect(archive, "fix-ru", game, manifest with { Targets = new Dictionary<string,string> {
            ["assets/data.gda"] = "../outside.gda", ["assets/other.gda"] = "other.gda" } })), "Trusted mapping still rejects outside target");
        foreach (var name in new[] { "../evil.gda", "a/../evil.gda", "a//b.gda", "a/./b.gda", "/evil.gda",
            @"a\b.gda", "C:evil.gda", "file.gda:stream", "aux.gda", "COM1.gda", "a./evil.gda", "a /evil.gda",
            "x\t.gda", "nested.zip", "run.exe", "script.ps1", "x\u00e9.gda" })
        {
            var bad = Zip((name, content, 0));
            check(Reject(() => ArchiveInspector.Inspect(bad, "fix-ru", game)), "Unsafe archive path/type refused: " + name.Replace("\t","tab"));
        }
        check(Reject(() => ArchiveInspector.Inspect(Zip(("same.gda", content, 0), ("SAME.gda", content, 0)), "fix-ru", game)),
            "Case-insensitive duplicates refused");
        check(Reject(() => ArchiveInspector.Inspect(Zip(("a.gda", content, 0), ("a.gda/b.gda", content, 0)), "fix-ru", game)),
            "File-directory collision refused");
        check(Reject(() => ArchiveInspector.Inspect(Zip(("symlink.gda", content, unchecked((int)0xA0000000))), "fix-ru", game))
            && Reject(() => ArchiveInspector.Inspect(Zip(("reparse.gda", content, 0x400)), "fix-ru", game)), "Symlink and reparse markers refused");
        check(Reject(() => ArchiveInspector.Inspect(Zip(("bomb.gda", new byte[1024*1024], 0)), "fix-ru", game)), "Compression ratio bounded");
        var broken = Path.Combine(root, "broken.zip");
        File.WriteAllBytes(broken, [1,2,3]);
        check(Reject(() => ArchiveInspector.Inspect(broken, "fix-ru", game)), "Malformed ZIP refused");
        check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive))) == hash
            && File.ReadAllBytes(Path.Combine(target, "other.gda")).SequenceEqual(content) && !File.Exists(Path.Combine(target, "data.gda")),
            "Read-only preview never extracts or replaces");
        check(ArchiveInspector.Inspect(Zip(("folder/", [], 0x10), ("folder/safe.gda", content, 0)), "fix-ru", game).Entries.Count == 1,
            "Explicit directory and contained resource accepted");
        check(Reject(() => ArchiveInspector.Inspect(Zip(("Foo/a.gda", content, 0), ("foo/b.gda", content, 0)), "fix-ru", game)),
            "Case-folded directory aliases refused");
        check(Reject(() => ArchiveInspector.Inspect(Zip(("a/", [], 0x10), ("a/", [], 0x10), ("a/b.gda", content, 0)), "fix-ru", game)),
            "Duplicate directories refused");
        string MutateZip(Action<byte[]> mutate)
        {
            string p = Zip(("safe.gda", content, 0));
            byte[] data = File.ReadAllBytes(p);
            mutate(data);
            File.WriteAllBytes(p, data);
            return p;
        }
        int Central(byte[] data) => (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(data.Length-22+16));
        check(Reject(() => ArchiveInspector.Inspect(MutateZip(data => { data[6] |= 1; data[Central(data)+8] |= 1; }), "fix-ru", game)),
            "Encrypted ZIP flags refused");
        check(Reject(() => ArchiveInspector.Inspect(MutateZip(data => { data[6] |= 8; data[Central(data)+8] |= 8; }), "fix-ru", game)),
            "Streamed descriptor subset refused");
        check(Reject(() => ArchiveInspector.Inspect(MutateZip(data => { data[14] ^= 0x01; data[Central(data)+16] ^= 0x01; }), "fix-ru", game)),
            "Matching headers with wrong payload CRC refused");
        check(Reject(() => ArchiveInspector.Inspect(MutateZip(data => data[30] ^= 1), "fix-ru", game)), "Mismatched local/central name refused");
        check(Reject(() => ArchiveInspector.Inspect(Zip(("too-large.gda", new byte[ArchiveInspector.MaxEntry + 1], 0)), "fix-ru", game)),
            "Per-entry declared size bounded");
        var tooLarge = Path.Combine(root, "large.zip");
        using (var stream = File.Create(tooLarge)) stream.SetLength(ArchiveInspector.MaxArchive + 1);
        check(Reject(() => ArchiveInspector.Inspect(tooLarge, "fix-ru", game)), "Physical archive size bounded");
        check(Reject(() => ArchiveInspector.Inspect(Zip(Enumerable.Range(0, ArchiveInspector.MaxEntries + 1)
            .Select(i => ($"file{i}.gda", content, 0)).ToArray()), "fix-ru", game)), "Entry count bounded");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            try { ArchiveInspector.Inspect(archive, "fix-ru", game, token: canceled.Token); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { check(true, "Cancellation checked"); }
        }
        check(Reject(() => ArchiveInspector.Inspect(Zip(("renamed.gda", [0x50,0x4b,3,4,0,0], 0)), "fix-ru", game))
            && Reject(() => ArchiveInspector.Inspect(Zip(("renamed.gda", [0x4d,0x5a,0,0], 0)), "fix-ru", game))
            && Reject(() => ArchiveInspector.Inspect(Zip(("renamed.gda", [0x37,0x7a,0xbc,0xaf,0x27,0x1c], 0)), "fix-ru", game)),
            "Renamed nested ZIP, executable and 7z signatures refused");

        string CommentZip(byte[] comment)
        {
            string p = Zip(("safe.gda", content, 0));
            byte[] data = File.ReadAllBytes(p);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(data.Length - 2), (ushort)comment.Length);
            File.WriteAllBytes(p, data.Concat(comment).ToArray());
            return p;
        }
        check(Reject(() => ArchiveInspector.Inspect(CommentZip([65, 66, 67]), "fix-ru", game)),
            "Archive comments refused to require exact end-of-file EOCD");
        byte[] ambiguous = new byte[22];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ambiguous, 0x06054b50);
        ambiguous[20] = 1; // fake later EOCD with inconsistent comment length
        check(Reject(() => ArchiveInspector.Inspect(CommentZip(ambiguous), "fix-ru", game)), "Ambiguous EOCD signature refused");
        check(ArchiveInspector.Inspect(Zip(("plain.gda", content, 0)), "fix-ru", game).Entries.Single().Name == "plain.gda",
            "Ordinary exact EOF EOCD remains accepted");

        Directory.CreateDirectory(Path.Combine(target, "data.gda"));
        check(ArchiveInspector.Inspect(archive, "fix-ru", game, manifest).Entries.Single(e => e.Name.EndsWith("data.gda")).Status == ArchiveEntryStatus.Blocked,
            "Existing directory blocks file target");
        check(Reject(() => ArchiveInspector.Inspect(archive, "fix-ru", game, manifest with { Targets = new Dictionary<string,string> {
            ["assets/data.gda"] = "dir.gda", ["assets/other.gda"] = "dir.gda/other.gda" } })), "Destination folder/file collision refused");

    }
}
