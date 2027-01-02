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
    }
}