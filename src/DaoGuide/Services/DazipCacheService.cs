using System.IO;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace DaoGuide;

internal enum DazipCacheState { Blocked, Ready, Cached, AlreadyCached }
internal sealed record DazipCacheOutcome(DazipCacheState State, string Message, string? Target, IReadOnlyList<DazipFile> Files);

// Cache exact original DAZIP bytes only. No installation, AddIns editing, execution or generic archive extraction.
internal sealed class DazipCacheService
{
    const long MaxBytes = 64L * 1024 * 1024;
    private static readonly object Gate = new();
    private readonly Preparation prep;
    private readonly IReadOnlyList<DazipProfile> profiles;

    internal DazipCacheService(Preparation prep) : this(prep, DazipProfiles.All) {}
    private DazipCacheService(Preparation prep, IReadOnlyList<DazipProfile> profiles)
    {
        this.prep = prep; this.profiles = profiles;
    }
#if DAO_GUIDE_TESTS
    internal static DazipCacheService ForTests(Preparation prep, DazipProfile profile) =>
        new(prep, [profile with { Files = Array.AsReadOnly(profile.Files.ToArray()) }]);
#endif

    internal DazipCacheOutcome Preview(string profileId, string archivePath, string extractedFolder) =>
        Process(profileId, archivePath ?? "", extractedFolder, false);
    internal DazipCacheOutcome Cache(string profileId, string archivePath, string extractedFolder, bool approved) =>
        approved ? Process(profileId, archivePath ?? "", extractedFolder, true) :
            new(DazipCacheState.Blocked, "Сначала проверьте пакет и подтвердите копирование.", null, []);

    internal DazipCacheOutcome PreviewPrepared(string profileId, string extractedFolder) =>
        Process(profileId, null, extractedFolder, false);
    internal DazipCacheOutcome CachePrepared(string profileId, string extractedFolder, bool approved) =>
        approved ? Process(profileId, null, extractedFolder, true) :
            new(DazipCacheState.Blocked, "Подтвердите копирование.", null, []);

    private DazipCacheOutcome Process(string id, string? archive, string source, bool copy)
    {
        lock (Gate)
        {
            DazipProfile? profile = null;
            string? target = null;
            bool pending = false;
            try
            {
                profile = profiles.SingleOrDefault(x => x.Id == id) ?? throw Bad("Неизвестный пакет.");
                ValidateProfile(profile);
                if (archive != null) archive = Safe(archive);
                source = Safe(source);
                string game = Safe(prep.Game), documents = Safe(prep.Documents);
                string store = Safe(prep.PackageStore);
                string cache = Safe(Path.Combine(store, "local-packages"));
                target = Safe(Path.Combine(cache, id));
                if (new[] { game, documents, store }.Any(root =>
                    (archive != null && Inside(archive, root)) || Inside(source, root) || Inside(root, source))
                    || (archive != null && Inside(archive, source)) || Inside(store, game) || Inside(store, documents)
                    || Inside(game, store) || Inside(documents, store))
                    throw Bad("Выберите папку пакета вне игры, документов игры и хранилища приложения.");
                using var input = new SelectedFiles(archive, source, profile);
                input.Verify();
                string existingParent = ExistingDirectory(cache);
                using var existingPins = new PackageFileSafety.ParentPins(existingParent);
                // Path checks deliberately use attributes instead of Exists, which hides access errors.
                if (Present(target))
                {
                    if (Present(cache)) _ = PackageFileSafety.Evidence(cache, true);
                    VerifyTree(target, profile.Files);
                    existingPins.Verify(); input.Verify();
                    return new(DazipCacheState.AlreadyCached, "Все исходные DAZIP уже сохранены без изменений.", target, profile.Files);
                }
                if (!copy)
                    return new(DazipCacheState.Ready, "Пакет совпадает с проверенным образцом. Можно сохранить оригинальные DAZIP для ручной установки через DAUpdater.", target, profile.Files);
                existingPins.Verify(); input.Verify();
                // Only create fixed cache ancestors after consent; no game paths are used for writes.
                string storeParent = Safe(Path.GetDirectoryName(store)!);
                using var storeParentPins = new PackageFileSafety.ParentPins(storeParent);
                if (!Present(store)) Directory.CreateDirectory(Safe(store));
                using var storePins = new PackageFileSafety.ParentPins(store);
                storeParentPins.Verify(); storePins.Verify();
                if (!Present(cache)) Directory.CreateDirectory(Safe(cache));
                using var cachePins = new PackageFileSafety.ParentPins(cache);
                if (Present(target)) throw Bad("Папка пакета появилась после проверки.");
                string stage = Safe(Path.Combine(cache, ".pending-" + Guid.NewGuid().ToString("N")));
                if (Present(stage)) throw Bad("Промежуточная папка уже существует.");
                Directory.CreateDirectory(stage); pending = true;
                var stageId = PackageFileSafety.Evidence(stage, true);
                using (var stagePins = new PackageFileSafety.ParentPins(stage))
                {
                    foreach (var file in profile.Files)
                    {
                        stagePins.Verify(); cachePins.Verify();
                        var path = Safe(Path.Combine(stage, file.Name));
                        using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                        VerifyCanonical(path, dest.SafeFileHandle);
                        var origin = input.Streams[file.Name]; origin.Position = 0;
                        if (origin.Length != file.Bytes) throw Bad("Размер исходного DAZIP изменился.");
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        var buffer = new byte[65536];
                        long remaining = file.Bytes;
                        while (remaining > 0)
                        {
                            int read = origin.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                            if (read == 0) throw Bad("Неполный DAZIP.");
                            hash.AppendData(buffer, 0, read); dest.Write(buffer, 0, read); remaining -= read;
                        }
                        if (origin.ReadByte() != -1 || !Matches(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256))
                            throw Bad("Содержимое DAZIP изменилось при копировании.");
                        dest.Flush(true);
                    }
                    stagePins.Verify();
                }
                cachePins.Verify(); input.Verify();
                if (VerifyTree(stage, profile.Files) != stageId || Present(target))
                    throw Bad("Промежуточная или целевая папка изменилась.");
                PackageFileSafety.MoveDirectory(stage, target, stageId);
                if (VerifyTree(target, profile.Files) != stageId)
                    throw Bad("Не удалось подтвердить итоговую папку.");
                cachePins.Verify(); input.Verify(); pending = false;
                return new(DazipCacheState.Cached,
                    "DAZIP сохранены без изменений. Установка в игру не выполнялась. Выберите нужные файлы в DAUpdater вручную.",
                    target, profile.Files);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or NotSupportedException or System.Security.SecurityException)
            {
                return new(DazipCacheState.Blocked,
                    "Копирование запрещено: " + ex.Message + (pending
                    ? " Проверьте папку пакета вручную: операция не подтверждена, промежуточные файлы могут остаться." : ""),
                    null, profile?.Files ?? []);
            }
        }
    }

    private static InvalidDataException Bad(string message) => new(message);
    private static bool Matches(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool Inside(string path, string root) => Matches(path, root) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static string Safe(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Split('\\', '/').Any(x => x.EndsWith(' ') || x.EndsWith('.')))
            throw Bad("Недопустимый путь.");
        string full = Preparation.SafePath(path);
        string lexical = Path.TrimEndingDirectorySeparator(path.Replace('/', '\\'));
        if (lexical.Length != full.Length || lexical.Length < 2 ||
            char.ToUpperInvariant(lexical[0]) != char.ToUpperInvariant(full[0]) ||
            !lexical.AsSpan(1).SequenceEqual(full.AsSpan(1)))
            throw Bad("Используйте фактическое имя пути, без псевдонимов.");
        // Even a path with a nonexistent leaf must have a canonical, existing ancestor.
        // The handle's normalized DOS path resolves 8.3 aliases and substituted drives.
        // Comparing all components at once avoids lexical overlap bypasses.
        for (string? p = full; p != null; p = Path.GetDirectoryName(p))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(p); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { continue; }
            using var handle = PackageFileSafety.OpenMetadata(p, attributes.HasFlag(FileAttributes.Directory));
            VerifyCanonical(p, handle);
            return full;
        }
        throw Bad("Не удалось подтвердить путь.");
    }
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);
    private static void VerifyCanonical(string expected, SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows()) throw Bad("Требуется Windows.");
        var final = new StringBuilder(32768);
        uint size = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 0);
        const string prefix = @"\\?\";
        if (size == 0 || size >= final.Capacity || !final.ToString().StartsWith(prefix, StringComparison.Ordinal))
            throw Bad("Не удалось подтвердить каноническое имя NTFS.");
        string actual = Path.TrimEndingDirectorySeparator(final.ToString()[prefix.Length..]);
        expected = Path.TrimEndingDirectorySeparator(expected);
        if (actual.Length != expected.Length || actual.Length < 2 ||
            char.ToUpperInvariant(actual[0]) != char.ToUpperInvariant(expected[0]) ||
            !actual.AsSpan(1).SequenceEqual(expected.AsSpan(1)))
            throw Bad("Используйте фактическое имя папки или файла, без псевдонимов и подмен.");
    }
    private static bool Present(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
    private static string ExistingDirectory(string path)
    {
        for (string? p = Safe(path); p != null; p = Path.GetDirectoryName(p))
            if (Present(p)) { _ = PackageFileSafety.Evidence(p, true); return p; }
        throw Bad("Хранилище недоступно.");
    }
    private static bool LegalName(string name) =>
        name.Length is > 6 and <= 200 && name.EndsWith(".dazip", StringComparison.OrdinalIgnoreCase)
        && name == Path.GetFileName(name) && !name.EndsWith(' ') && !name.EndsWith('.') &&
        !name.Any(c => Path.GetInvalidFileNameChars().Contains(c) || c is ':' or '/' or '\\')
        && !Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(\.|$)", RegexOptions.IgnoreCase);
    private static bool ValidHash(string hash) => Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z");
    private static void ValidateProfile(DazipProfile p)
    {
        if (!Regex.IsMatch(p.Id, @"\A[a-z0-9][a-z0-9-]{0,63}\z") || p.ArchiveBytes is <= 0 or > MaxBytes
            || !ValidHash(p.ArchiveSha256) || p.Files.Count is <= 0 or > 64
            || p.Files.Any(f => !LegalName(f.Name) || f.Bytes is <= 0 or > MaxBytes ||
                !ValidHash(f.Sha256) || !Regex.IsMatch(f.Uid, @"\A[A-Za-z0-9_]{1,128}\z"))
            || p.Files.Sum(f => f.Bytes) > MaxBytes ||
            p.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != p.Files.Count)
            throw Bad("Недопустимый профиль пакета.");
    }
    private static void ExactNames(string directory, IReadOnlyList<DazipFile> files)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFileSystemEntries(Safe(directory)))
        {
            string name = Path.GetFileName(path);
            if (!seen.Add(name) || !files.Any(f => f.Name == name))
                throw Bad("В папке есть лишний файл или имя не совпадает с образцом.");
        }
        if (seen.Count != files.Count) throw Bad("В папке не хватает DAZIP.");
    }
    private static byte[] Magic(DazipArchiveFormat format) => format switch
    {
        DazipArchiveFormat.Zip => [0x50, 0x4b, 0x03, 0x04],
        DazipArchiveFormat.Rar4 => [0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0],
        DazipArchiveFormat.Rar5 => [0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 1, 0],
        _ => throw Bad("Неизвестный формат архива.")
    };
    private static void CheckBytes(FileStream file, long length, string sha, byte[] magic)
    {
        if (file.Length != length || length < magic.Length) throw Bad("Размер файла не совпадает с образцом.");
        byte[] prefix = new byte[magic.Length]; file.Position = 0; file.ReadExactly(prefix);
        if (!prefix.SequenceEqual(magic)) throw Bad("Формат файла не совпадает с образцом.");
        file.Position = 0;
        if (!Matches(Convert.ToHexString(SHA256.HashData(file)), sha)) throw Bad("SHA-256 файла не совпадает с образцом.");
        file.Position = 0;
    }
    private static FileStream OpenRead(string path)
    {
        path = Safe(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { VerifyCanonical(path, stream.SafeFileHandle); return stream; }
        catch { stream.Dispose(); throw; }
    }
    private static PackageFileSafety.Identity VerifyTree(string root, IReadOnlyList<DazipFile> files)
    {
        using var pins = new PackageFileSafety.ParentPins(root);
        var identity = PackageFileSafety.Evidence(root, true);
        ExactNames(root, files);
        foreach (var f in files)
        {
            var path = Safe(Path.Combine(root, f.Name));
            using var stream = OpenRead(path);
            var expected = PackageFileSafety.Evidence(stream.SafeFileHandle, false);
            CheckBytes(stream, f.Bytes, f.Sha256, Magic(DazipArchiveFormat.Zip));
            if (PackageFileSafety.Evidence(path, false) != expected)
                throw Bad("DAZIP был заменён.");
        }
        ExactNames(root, files); pins.Verify();
        return identity;
    }

    // Permit only the ordinary unnamed stream and an optional bounded Mark-of-the-Web stream
    // on the selected outer download. Neither stream is ever copied to the package cache.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, byte[] buffer, uint size);

    private static void CheckArchive(SafeFileHandle handle)
    {
        PackageFileSafety.CheckOrdinaryFile(handle);
        byte[] buffer = new byte[65536];
        if (!GetFileInformationByHandleEx(handle, 7, buffer, (uint)buffer.Length))
            throw Bad("Не удалось проверить потоки исходного архива.");
        int offset = 0;
        bool data = false, motw = false;
        while (true)
        {
            if (offset > buffer.Length - 24) throw Bad("Некорректные потоки архива.");
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));
            uint bytes = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset+4));
            long length = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(offset+8));
            if (bytes == 0 || bytes % 2 != 0 || bytes > buffer.Length - offset - 24 || length < 0)
                throw Bad("Некорректные потоки архива.");
            string name = System.Text.Encoding.Unicode.GetString(buffer, offset+24, (int)bytes);
            if (name == "::$DATA" && !data) data = true;
            else if (name == ":Zone.Identifier:$DATA" && !motw && length <= 4096) motw = true;
            else throw Bad("Исходный архив содержит неожиданный дополнительный поток.");
            if (next == 0) break;
            if (next % 8 != 0 || next < 24 + bytes || next > buffer.Length - offset)
                throw Bad("Некорректные потоки архива.");
            offset += (int)next;
        }
        if (!data) throw Bad("Основной поток архива не обнаружен.");
    }
    private sealed class SelectedFiles : IDisposable
    {
        private readonly string? archive; private readonly string source;
        private readonly DazipProfile profile;
        private readonly PackageFileSafety.ParentPins pins;
        private FileStream? outer;
        private readonly Dictionary<string, PackageFileSafety.Identity> identities = new(StringComparer.Ordinal);
        internal Dictionary<string, FileStream> Streams { get; } = new(StringComparer.Ordinal);
        internal SelectedFiles(string? archive, string source, DazipProfile profile)
        {
            this.archive = archive; this.source = source; this.profile = profile;
            pins = archive == null ? new(source) : new(source, Path.GetDirectoryName(archive)!);
            try
            {
                ExactNames(source, profile.Files);
                if (archive != null) outer = OpenRead(archive);
                // The downloaded outer archive may carry Mark-of-the-Web. Its unnamed stream is
                // verified, never copied or extracted by this service; do not strip/modify ADS.
                if (outer != null) CheckArchive(outer.SafeFileHandle);
                foreach (var f in profile.Files)
                {
                    var path = Safe(Path.Combine(source, f.Name));
                    var stream = OpenRead(path); Streams.Add(f.Name, stream);
                    identities.Add(f.Name, PackageFileSafety.Evidence(stream.SafeFileHandle, false));
                }
                Verify();
            }
            catch { Dispose(); throw; }
        }
        internal void Verify()
        {
            pins.Verify(); if (archive != null) { _ = Safe(archive); CheckArchive(outer!.SafeFileHandle);
            CheckBytes(outer, profile.ArchiveBytes, profile.ArchiveSha256, Magic(profile.Format)); }
            ExactNames(source, profile.Files);
            foreach (var f in profile.Files)
            {
                var stream = Streams[f.Name];
                if (PackageFileSafety.Evidence(stream.SafeFileHandle, false) != identities[f.Name] ||
                    PackageFileSafety.Evidence(Safe(Path.Combine(source, f.Name)), false) != identities[f.Name])
                    throw Bad("Исходный DAZIP был заменён.");
                CheckBytes(stream, f.Bytes, f.Sha256, Magic(DazipArchiveFormat.Zip));
            }
            pins.Verify();
        }
        public void Dispose()
        {
            foreach (var s in Streams.Values) s.Dispose();
            outer?.Dispose(); pins.Dispose();
        }
    }
}
