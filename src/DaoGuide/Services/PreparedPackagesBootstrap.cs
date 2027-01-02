using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DaoGuide;

// Setup can import only pre-prepared, exact local inventories. No archive extraction,
// arbitrary file copy, downloads, game paths, or replacement of existing packages.
internal static class PreparedPackagesBootstrap
{
    internal sealed record Entry(string RelativePath, long Bytes, string Sha256);
    internal static bool Import(string sourceRoot, string installRoot, string ids)
    {
        try
        {
            sourceRoot = Preparation.SafePath(sourceRoot);
            installRoot = Preparation.SafePath(installRoot);
            if (!Path.GetFileName(sourceRoot).Equals("Packages", StringComparison.OrdinalIgnoreCase)) return false;
            var known = DazipProfiles.All.ToDictionary(p => p.Id, p => p.Files.Select(f => new Entry(f.Name, f.Bytes, f.Sha256)).ToArray(), StringComparer.Ordinal);
            known.Add("base-ru", BaseRuProfile.ReviewedLocal.Files.Select(f => new Entry(f.Path, f.Bytes, f.Sha256)).ToArray());
            string[] requested = ids.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (requested.Length == 0 || requested.Distinct(StringComparer.Ordinal).Count() != requested.Length || requested.Any(id => !known.ContainsKey(id))) return false;
            if (!Directory.Exists(sourceRoot)) return false;
            VerifyNames(sourceRoot); VerifyNames(installRoot);
            if (Overlap(sourceRoot, installRoot)) return false;
            // Refuse accidentally selecting a game or BioWare documents folder as the app destination.
            for (string? p = installRoot; p != null; p = Path.GetDirectoryName(p))
                if (File.Exists(Path.Combine(p, "bin_ship", "DAOrigins.exe")) || Directory.Exists(Path.Combine(p, "packages", "core"))
                    || Path.GetFileName(p).Equals("Dragon Age", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Path.GetFileName(Path.GetDirectoryName(p)), "BioWare", StringComparison.OrdinalIgnoreCase)) return false;
            using var pins = new PackageFileSafety.ParentPins(sourceRoot, installRoot);
            string packageRoot = Preparation.SafePath(Path.Combine(installRoot, "Packages"));
            Directory.CreateDirectory(packageRoot);
            pins.Verify();
            bool all = true;
            foreach (string id in requested)
                all &= CopySet(Path.Combine(sourceRoot, id), packageRoot, id, known[id]);
            return all;
        }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception;

    // Verify actual long names to refuse NTFS short aliases and resolve overlap through volume/file identity,
    // including SUBST paths. Both paths must already be existing directories.
    private static void VerifyNames(string path)
    {
        path = Preparation.SafePath(path);
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            var parent = Path.GetDirectoryName(p);
            if (parent == null) break;
            if (!Directory.EnumerateFileSystemEntries(parent).Any(e => Path.GetFileName(e).Equals(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Не подтверждено длинное имя папки.");
        }
    }

    private static (uint, uint, uint) Physical(string path)
    {
        var identity = PackageFileSafety.Evidence(path, true);
        return (identity.Volume, identity.IndexHigh, identity.IndexLow);
    }

    private static bool Overlap(string a, string b)
    {
        var first = Physical(a); var second = Physical(b);
        for (string? p = a; p != null; p = Path.GetDirectoryName(p)) if (Physical(p) == second) return true;
        for (string? p = b; p != null; p = Path.GetDirectoryName(p)) if (Physical(p) == first) return true;
        return false;
    }

    internal static bool CopySet(string source, string destinationRoot, string id, IReadOnlyList<Entry> entries)
    {
        try
        {
            source = Preparation.SafePath(source); destinationRoot = Preparation.SafePath(destinationRoot);
            VerifyNames(source); VerifyNames(destinationRoot);
            if (Overlap(source, destinationRoot)) return false;
            using var roots = new PackageFileSafety.ParentPins(source, destinationRoot);
            var destination = Preparation.SafePath(Path.Combine(destinationRoot, id));
            // No writes if the existing package has been saved by a prior setup, even if it is now different.
            if (Directory.Exists(destination)) { ValidateTree(destination, entries, hash: true); return true; }
            ValidateTree(source, entries, hash: true);
            if (new DriveInfo(Path.GetPathRoot(destinationRoot)!).AvailableFreeSpace < entries.Sum(e => e.Bytes)) return false;
            string stage = Preparation.SafePath(Path.Combine(destinationRoot, ".pending-" + Guid.NewGuid().ToString("N")));
            if (!CreateDirectory(stage, IntPtr.Zero)) return false;
            using (var stagePins = new PackageFileSafety.ParentPins(stage))
            {
                foreach (var e in entries)
                {
                    string file = Inside(source, e.RelativePath), output = Inside(stage, e.RelativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(file)!, Path.GetDirectoryName(output)!);
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var original = PackageFileSafety.Evidence(input.SafeFileHandle, false);
                    if (input.Length != e.Bytes || Convert.ToHexString(SHA256.HashData(input)) != e.Sha256) return false;
                    input.Position = 0;
                    using (var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { input.CopyTo(target); target.Flush(true); }
                    if (PackageFileSafety.Evidence(input.SafeFileHandle, false) != original || PackageFileSafety.Evidence(file, false) != original) return false;
                    pins.Verify();
                    VerifyFile(output, e);
                }
                ValidateTree(stage, entries, hash: false);
                stagePins.Verify();
            }
            var stageIdentity = PackageFileSafety.Evidence(stage, true);
            roots.Verify();
            // Atomic rename in same destination volume; destination must still be absent.
            Directory.Move(stage, destination);
            return PackageFileSafety.Evidence(destination, true) == stageIdentity;
        }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }

    private static string Inside(string root, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(n => n is "" or "." or ".." || n.TrimEnd(' ', '.') != n))
            throw new InvalidDataException("Путь файла вне набора.");
        return Preparation.SafePath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static void ValidateTree(string root, IReadOnlyList<Entry> entries, bool hash)
    {
        using var rootPins = new PackageFileSafety.ParentPins(root);
        var expected = entries.ToDictionary(e => Inside(root, e.RelativePath), StringComparer.OrdinalIgnoreCase);
        var expectedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        foreach (var file in expected.Keys)
            for (var p = Path.GetDirectoryName(file)!; !expectedDirectories.Contains(p); p = Path.GetDirectoryName(p)!) expectedDirectories.Add(p);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(string directory)
        {
            using var pins = new PackageFileSafety.ParentPins(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                if (expectedDirectories.Contains(path)) Walk(path);
                else if (expected.TryGetValue(path, out var item) && found.Add(path))
                {
                    if (hash) VerifyFile(path, item);
                    else _ = PackageFileSafety.Evidence(path, false);
                }
                else throw new InvalidDataException("Неожиданный файл в наборе.");
            }
            pins.Verify();
        }
        Walk(root);
        if (found.Count != expected.Count) throw new InvalidDataException("Набор неполный.");
        rootPins.Verify();
    }

    private static void VerifyFile(string path, Entry entry)
    {
        using var file = new FileStream(Preparation.SafePath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        var identity = PackageFileSafety.Evidence(file.SafeFileHandle, false);
        if (file.Length != entry.Bytes || Convert.ToHexString(SHA256.HashData(file)) != entry.Sha256 ||
            PackageFileSafety.Evidence(file.SafeFileHandle, false) != identity || PackageFileSafety.Evidence(path, false) != identity)
            throw new InvalidDataException("Контрольная сумма файла не совпадает.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr security);
}