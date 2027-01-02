using System.Security.Cryptography;
using DaoGuide;

static class PreparedPackagesBootstrapTests
{
    public static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "DaoPrepared-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "Packages", "fixture");
        var destination = Path.Combine(root, "app", "Packages");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        byte[] expected = [1, 2, 3];
        string name = "known.bin";
        var path = Path.Combine(source, name);
        File.WriteAllBytes(path, expected);
        var manifest = new[] { new PreparedPackagesBootstrap.Entry(name, expected.Length, Convert.ToHexString(SHA256.HashData(expected))) };
        File.WriteAllText(Path.Combine(source, "unexpected.exe"), "not executable");
        check(!PreparedPackagesBootstrap.CopySet(source, destination, "fixture", manifest) && !Directory.Exists(Path.Combine(destination, "fixture")), "Setup refuses unknown sidecar entries");
        File.Delete(Path.Combine(source, "unexpected.exe"));
        File.WriteAllBytes(path, [9, 8, 7]);
        check(!PreparedPackagesBootstrap.CopySet(source, destination, "fixture", manifest) && !Directory.Exists(Path.Combine(destination, "fixture")), "Setup rejects wrong hash, no visible package");
        File.WriteAllBytes(path, expected);
        check(PreparedPackagesBootstrap.CopySet(source, destination, "fixture", manifest) && File.ReadAllBytes(Path.Combine(destination, "fixture", name)).SequenceEqual(expected), "Setup copies only known verified files without source archive");
        check(PreparedPackagesBootstrap.CopySet(source, destination, "fixture", manifest), "Setup verified package upgrade is no-op");
        File.WriteAllBytes(Path.Combine(destination, "fixture", name), [6]);
        check(!PreparedPackagesBootstrap.CopySet(source, destination, "fixture", manifest) && File.ReadAllBytes(Path.Combine(destination, "fixture", name)).SequenceEqual(new byte[] {6}), "Setup preserves conflicting existing files");
        check(!PreparedPackagesBootstrap.CopySet(source, Path.GetDirectoryName(source)!, "fixture", manifest), "Setup refuses source and destination overlap");
        var cleanDest = Path.Combine(root, "collision", "Packages"); Directory.CreateDirectory(cleanDest);
        check(!PreparedPackagesBootstrap.CopySet(source, cleanDest, "fixture", manifest, stage =>
        {
            Directory.CreateDirectory(Path.Combine(cleanDest, "fixture"));
            File.WriteAllText(Path.Combine(cleanDest, "fixture", "keep.txt"), "not ours");
        }) && !Directory.EnumerateDirectories(cleanDest, ".pending-*").Any()
            && File.ReadAllText(Path.Combine(cleanDest, "fixture", "keep.txt")) == "not ours", "Setup collision cleans only own staging, preserves competing target");
        var tamperDest = Path.Combine(root, "tamper", "Packages"); Directory.CreateDirectory(tamperDest);
        string? pending = null;
        check(!PreparedPackagesBootstrap.CopySet(source, tamperDest, "fixture", manifest, stage =>
        {
            pending = stage; File.WriteAllText(Path.Combine(stage, "foreign.txt"), "foreign");
            throw new IOException("synthetic failure");
        }) && pending != null && File.ReadAllText(Path.Combine(pending, "foreign.txt")) == "foreign"
            && PreparedPackagesBootstrap.LastIncompleteStage == pending, "Setup preserves tampered staging and reports retained path");
        var driftDest = Path.Combine(root, "drift", "Packages"); Directory.CreateDirectory(driftDest);
        string? drift = null;
        check(!PreparedPackagesBootstrap.CopySet(source, driftDest, "fixture", manifest, stage =>
        {
            drift = stage; File.WriteAllBytes(Path.Combine(stage, name), [6, 6, 6]);
        }) && drift != null && !Directory.Exists(Path.Combine(driftDest, "fixture"))
            && File.ReadAllBytes(Path.Combine(drift, name)).SequenceEqual(new byte[] {6, 6, 6}), "Setup refuses same-identity staged content mutation");
        var substituteDest = Path.Combine(root, "substitute", "Packages"); Directory.CreateDirectory(substituteDest);
        string? substitute = null;
        check(!PreparedPackagesBootstrap.CopySet(source, substituteDest, "fixture", manifest, stage =>
        {
            substitute = stage; Directory.Move(stage, stage + ".original"); Directory.CreateDirectory(stage);
            File.WriteAllBytes(Path.Combine(stage, name), expected);
        }) && substitute != null && !Directory.Exists(Path.Combine(substituteDest, "fixture"))
            && File.Exists(Path.Combine(substitute, name)) && File.Exists(Path.Combine(substitute + ".original", name)), "Setup refuses same-byte substituted staging directory");
    }
}