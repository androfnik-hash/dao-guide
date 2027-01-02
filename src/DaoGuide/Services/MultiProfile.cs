using System.IO;
using System.Security.Cryptography;

namespace DaoGuide;

// Factual metadata from the official Nexus file 1000008245; no mod payload is distributed.
// Source archive authenticity and extracted-tree equivalence are verified separately.
internal sealed record ReviewedErf(string Name, long Bytes, string Sha256, bool Install);
internal sealed record ReviewedRarProfile(string ArchiveSha256, long ArchiveBytes, IReadOnlyList<ReviewedErf> Files);
internal static class MultiProfile
{
    internal const string Source = "https://www.nexusmods.com/dragonage/mods/4959?tab=files&file_id=1000008245";
    internal const string Name = "PatchFixMultiDAO";
    internal static readonly ReviewedRarProfile Official = new(
        "094D6B96554E6D4F7779A26292AB5F402C68DDFEC311788E899423FD2FA1965B", 4724633,
        Array.AsReadOnly(new ReviewedErf[] {
            new("base.erf", 31329196, "3995BB67C69F7D1BE5B76ACED328143AD8E84E1800BC3A526A65E52559009F88", true),
            new("module_1.erf", 192304, "82C95148D2445BCF4EB031EA83E7E19A1BA5644219708FF3F3EE7CDC3CE0D585", true),
            new("module_2.erf", 66172, "4B7D2E493B04EA326CFB6A259E652DD48A223E22B7F6E7D10B3C65B8AEE8B2CA", true),
            new("module_3.erf", 19100, "5E8D0183F659645675AD84721BC4118C0D2EA715BE2AAF0487F5E1FB0945953D", false)
        }));
}

internal sealed record FolderPlanPreview(PackageResult State, string Message, string? Target, string ArchiveSha256, IReadOnlyList<ReviewedErf> Files);

internal sealed class VerifiedFolderSource : IDisposable
{
    private static readonly byte[] Rar4 = [0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x00];
    private static readonly byte[] Erf2 = [0x45, 0, 0x52, 0, 0x46, 0, 0x20, 0, 0x56, 0, 0x32, 0];
    internal const long MaxErf = 32 * 1024 * 1024; // only the reviewed ERF package may use this bound
    private readonly Dictionary<string, (ReviewedErf File, FileStream Handle, PackageFileSafety.Identity Identity)> files = new(StringComparer.Ordinal);
    private readonly FileStream archive;
    private readonly string root;
    private readonly ReviewedRarProfile profile;
    private readonly PackageFileSafety.Identity directoryIdentity;
    internal FileStream Archive => archive;
    internal IReadOnlyList<ReviewedErf> Inventory => profile.Files;

    private VerifiedFolderSource(string archivePath, string folder, ReviewedRarProfile profile, Preparation prep)
    {
        this.profile = profile;
        root = Preparation.SafePath(folder);
        if (!Path.GetFileName(root).Equals(MultiProfile.Name, StringComparison.OrdinalIgnoreCase)
            || Overlaps(root, prep.Game) || Overlaps(root, prep.Documents) || Overlaps(root, prep.PackageStore))
            throw new InvalidDataException("Выберите отдельную распакованную папку PatchFixMultiDAO вне игры, документов и хранилища.");
        if (!Path.GetExtension(archivePath).Equals(".rar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите официальный RAR, не переименованный ZIP.");
        if (profile.Files.Count != 4 || profile.Files.Count(f => f.Install) != 3 ||
            profile.Files.Any(f => f.Name is not ("base.erf" or "module_1.erf" or "module_2.erf" or "module_3.erf")
                || f.Install != (f.Name != "module_3.erf") || f.Bytes < Erf2.Length || f.Bytes > MaxErf)
            || profile.Files.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != 4
            || profile.Files.Sum(f => f.Bytes) > ArchiveInspector.MaxTotal)
            throw new InvalidDataException("Недопустимый доверенный профиль ERF.");
        archive = new FileStream(Preparation.SafePath(archivePath), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            PackageFileSafety.CheckOrdinaryFile(archive.SafeFileHandle);
            if (archive.Length != profile.ArchiveBytes || archive.Length <= 0 || archive.Length > ArchiveInspector.MaxArchive)
                throw new InvalidDataException("Размер официального RAR не совпадает.");
            RequireMagic(archive, Rar4);
            archive.Position = 0;
            if (Convert.ToHexString(SHA256.HashData(archive)) != profile.ArchiveSha256)
                throw new InvalidDataException("SHA-256 официального RAR не совпадает.");
            directoryIdentity = PackageFileSafety.Evidence(root, true);
            CheckNames();
            foreach (var f in profile.Files)
            {
                string path = Preparation.SafePath(Path.Combine(root, f.Name));
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    var identity = PackageFileSafety.Evidence(stream.SafeFileHandle, false);
                    VerifyErf(stream, f);
                    files.Add(f.Name, (f, stream, identity));
                }
                catch { stream.Dispose(); throw; }
            }
            Verify();
        }
        catch { Dispose(); throw; }
    }

    internal static VerifiedFolderSource Open(string archive, string folder, ReviewedRarProfile profile, Preparation prep) =>
        new(archive, folder, profile, prep);

    private static bool Overlaps(string a, string b) =>
        a.Equals(b, StringComparison.OrdinalIgnoreCase) || a.StartsWith(Path.TrimEndingDirectorySeparator(b) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || b.StartsWith(Path.TrimEndingDirectorySeparator(a) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private void CheckNames()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFileSystemEntries(Preparation.SafePath(root)))
        {
            string safe = Preparation.SafePath(path);
            string name = Path.GetFileName(safe);
            if (!profile.Files.Any(f => f.Name == name) || !seen.Add(name)
                || File.GetAttributes(safe).HasFlag(FileAttributes.Directory))
                throw new InvalidDataException("Распакованная папка содержит постороннюю запись или неверное имя.");
        }
        if (seen.Count != profile.Files.Count) throw new InvalidDataException("Распакованный набор неполный: нужны все четыре оригинальных ERF.");
    }

    internal void Verify()
    {
        PackageFileSafety.CheckOrdinaryFile(archive.SafeFileHandle);
        if (PackageFileSafety.Evidence(root, true) != directoryIdentity) throw new InvalidDataException("Распакованная папка изменилась.");
        CheckNames();
        foreach (var pair in files.Values)
        {
            if (PackageFileSafety.Evidence(pair.Handle.SafeFileHandle, false) != pair.Identity
                || PackageFileSafety.Evidence(Path.Combine(root, pair.File.Name), false) != pair.Identity)
                throw new InvalidDataException("Распакованный файл изменился.");
            VerifyErf(pair.Handle, pair.File);
        }
    }

    private static void RequireMagic(FileStream stream, byte[] magic)
    {
        stream.Position = 0;
        byte[] bytes = new byte[magic.Length];
        stream.ReadExactly(bytes);
        if (!bytes.SequenceEqual(magic)) throw new InvalidDataException("Неверный заголовок формата.");
    }

    private static void VerifyErf(FileStream stream, ReviewedErf f)
    {
        if (stream.Length != f.Bytes) throw new InvalidDataException("Размер ERF не совпадает: " + f.Name);
        RequireMagic(stream, Erf2);
        stream.Position = 0;
        if (Convert.ToHexString(SHA256.HashData(stream)) != f.Sha256)
            throw new InvalidDataException("SHA-256 ERF не совпадает: " + f.Name);
    }

    internal void Copy(string entry, FileStream destination)
    {
        if (!files.TryGetValue(entry, out var item) || !item.File.Install)
            throw new InvalidDataException("Файл не разрешён для установки.");
        VerifyErf(item.Handle, item.File);
        item.Handle.Position = 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long read = 0; int n;
        while ((n = item.Handle.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (n > item.File.Bytes - read) throw new InvalidDataException("Размер ERF изменился.");
            read += n;
            sha.AppendData(buffer, 0, n);
            destination.Write(buffer, 0, n);
        }
        if (read != item.File.Bytes || Convert.ToHexString(sha.GetHashAndReset()) != item.File.Sha256)
            throw new InvalidDataException("Копия ERF не соответствует проверенному профилю.");
    }
    public void Dispose()
    {
        foreach (var f in files.Values) f.Handle.Dispose();
        archive.Dispose();
    }
}
