using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace DaoGuide;

internal static class ArchiveInspector
{
    internal const int MaxEntries = 1024;
    internal const long MaxArchive = 64 * 1024 * 1024;
    internal const long MaxEntry = 16 * 1024 * 1024;
    internal const long MaxTotal = 64 * 1024 * 1024;
    private const int MaxRatio = 200;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".gda", ".2da", ".m2da", ".tlk", ".dlg", ".utc", ".uti", ".utp", ".dds", ".tga", ".xml", ".txt" };

    internal static ArchivePreview Inspect(string archivePath, string componentId, string game,
        VerifiedArchiveProfile? profile = null, CancellationToken token = default)
    {
        if (componentId is not ("fix-ru" or "fix-multi" or "ftg"))
            throw new InvalidDataException("Для этого компонента предпросмотр ZIP не поддерживается.");
        if (!Path.GetExtension(archivePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите локальный ZIP.");
        game = Preparation.SafePath(game);
        if (!File.GetAttributes(game).HasFlag(FileAttributes.Directory))
            throw new InvalidDataException("Папка игры недоступна.");
        using var file = new FileStream(Preparation.SafePath(archivePath), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > MaxArchive)
            throw new InvalidDataException("Размер ZIP вне допустимого диапазона (до 64 МиБ).");
        string archiveHash = ReadHash(file, file.Length, MaxArchive, token);
        ValidateHeaders(file, token);
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is 0 or > MaxEntries) throw Bad("Количество записей вне допустимого диапазона.");
        var paths = new Dictionary<string, (string Name, bool Directory)>(StringComparer.OrdinalIgnoreCase);
        var explicitPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ArchiveEntryPreview>();
        long total = 0;
        foreach (var e in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            bool directory = e.FullName.EndsWith('/');
            string name = CheckedName(directory ? e.FullName[..^1] : e.FullName, directory);
            if (!explicitPaths.Add(name)) throw Bad("Повтор записи ZIP.");
            var segments = name.Split('/');
            for (int i = 1; i < segments.Length; i++)
                Register(string.Join('/', segments.Take(i)), true, paths);
            Register(name, directory, paths);

            var mode = (e.ExternalAttributes >> 16) & 0xF000;
            if ((e.ExternalAttributes & 0x400) != 0 || (mode != 0 && mode != (directory ? 0x4000 : 0x8000))
                || (!directory && (e.ExternalAttributes & 0x10) != 0))
                throw Bad("Ссылки, специальные и перенаправленные записи ZIP запрещены.");
            long size = e.Length, compressed = e.CompressedLength;
            if (size < 0 || compressed < 0 || size > MaxEntry || compressed > MaxArchive || size > MaxTotal - total
                || (size > 0 && (compressed == 0 || size > compressed * MaxRatio)) || (directory && size != 0))
                throw Bad("Превышен лимит размера, коэффициента сжатия или данных в каталоге.");
            total += size;
            using var input = e.Open();
            string sha = ReadHash(input, size, MaxEntry, token, e.Crc32);
            if (!directory) entries.Add(new(name, size, sha, null, ArchiveEntryStatus.Unverified));
        }
        if (entries.Count == 0) throw Bad("ZIP не содержит разрешённых файлов.");

        // Production has no reviewed real archive profiles yet; no external manifest is accepted.
        if (profile == null || !profile.Sha256.Equals(archiveHash, StringComparison.OrdinalIgnoreCase))
            return new(componentId, archiveHash, entries.ToArray(), false);
        if (profile.ComponentId != componentId || profile.Targets.Count != entries.Count
            || componentId is not ("fix-ru" or "ftg"))
            throw Bad("Профиль не соответствует компоненту или составу ZIP.");
        var scope = Path.Combine(game, "packages", "core", "override",
            componentId == "fix-ru" ? "PatchFixRuDAO" : "FTG_UIMOD");
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetPaths = new Dictionary<string, (string Name, bool Directory)>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ArchiveEntryPreview>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!profile.Targets.Keys.Contains(entry.Name, StringComparer.Ordinal) || !profile.Targets.TryGetValue(entry.Name, out var mapped)) throw Bad("Нет точного пути из доверенного профиля.");
            string relative = CheckedName(mapped, false);
            if (!targets.Add(relative)) throw Bad("Повтор назначения.");
            var segments = relative.Split('/');
            for (int i = 1; i < segments.Length; i++)
                Register(string.Join('/', segments.Take(i)), true, targetPaths);
            Register(relative, false, targetPaths);
            string destination = Path.GetFullPath(Path.Combine(scope, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(Path.TrimEndingDirectorySeparator(scope) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw Bad("Назначение выходит за пределы компонента.");
            var status = TargetStatus(destination, entry.Sha256, entry.Bytes, token);
            result.Add(entry with { Target = Path.GetRelativePath(game, destination), Status = status });
        }
        return new(componentId, archiveHash, result.ToArray(), true);
    }

    private static ArchiveEntryStatus TargetStatus(string destination, string expected, long bytes, CancellationToken token)
    {
        try
        {
            string safe = Preparation.SafePath(destination);
            // Any existing ancestor that is a file blocks the planned destination.
            for (var parent = Path.GetDirectoryName(safe); parent != null; parent = Path.GetDirectoryName(parent))
            {
                try { if (!File.GetAttributes(parent).HasFlag(FileAttributes.Directory)) return ArchiveEntryStatus.Blocked; }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            }
            if (File.GetAttributes(safe).HasFlag(FileAttributes.Directory)) return ArchiveEntryStatus.Blocked;
            using var existing = new FileStream(safe, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (existing.Length != bytes) return ArchiveEntryStatus.Conflict;
            return ReadHash(existing, bytes, MaxEntry, token) == expected
                ? ArchiveEntryStatus.Identical : ArchiveEntryStatus.Conflict;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return ArchiveEntryStatus.New; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { return ArchiveEntryStatus.Blocked; }
    }

    private static string CheckedName(string name, bool directory)
    {
        if (name.Length is 0 or > 240) throw Bad("Недопустимая длина пути ZIP.");
        foreach (var part in name.Split('/'))
        {
            if (part.Length is 0 or > 100 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')
                || part.Any(c => !(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.' or ' ')))
                throw Bad("Небезопасное или неподдерживаемое имя ZIP.");
            string stem = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && stem[3] is >= '0' and <= '9'
                && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))))
                throw Bad("Зарезервированное имя Windows.");
        }
        if (!directory && !Extensions.Contains(Path.GetExtension(name)))
            throw Bad("Тип файла вне разрешённого списка предпросмотра.");
        return name;
    }

    private static void Register(string name, bool directory, Dictionary<string, (string Name, bool Directory)> paths)
    {
        if (paths.TryGetValue(name, out var prior))
        {
            if (prior.Directory != directory || prior.Name != name) throw Bad("Коллизия имён или файла с каталогом.");
        }
        else paths.Add(name, (name, directory));
    }

    private static string ReadHash(Stream stream, long count, long maximum, CancellationToken token, uint? expectedCrc = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        byte[] prefix = new byte[512];
        int prefixLength = 0;
        uint crc = uint.MaxValue;
        long read = 0;
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (n > maximum - read || n > count - read) throw Bad("Фактический объём данных превышает заявленный.");
            read += n;
            sha.AppendData(buffer, 0, n);
            if (expectedCrc.HasValue)
            {
                int prefixBytes = Math.Min(prefix.Length - prefixLength, n);
                buffer.AsSpan(0, prefixBytes).CopyTo(prefix.AsSpan(prefixLength));
                prefixLength += prefixBytes;
                for (int i = 0; i < n; i++) crc = CrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            }
        }
        if (read != count || (expectedCrc.HasValue && ~crc != expectedCrc.Value)) throw Bad("Неверная длина или CRC ZIP.");
        if (expectedCrc.HasValue && DisallowedSignature(prefix.AsSpan(0, prefixLength)))
            throw Bad("Обнаружена сигнатура вложенного архива или исполняемого файла.");
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    // Extension checks are not authenticity checks. Also reject common nested archive/executable
    // signatures even when renamed as a resource; this is deliberately not a malware scanner.
    private static bool DisallowedSignature(ReadOnlySpan<byte> prefix) =>
        prefix.StartsWith("PK\x03\x04"u8) || prefix.StartsWith("PK\x05\x06"u8)
        || prefix.StartsWith("PK\x07\x08"u8) || prefix.StartsWith("Rar!\x1a\x07"u8)
        || prefix.StartsWith(new byte[] { 0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c })
        || prefix.StartsWith(new byte[] { 0x1f, 0x8b }) || prefix.StartsWith("BZh"u8)
        || prefix.StartsWith(new byte[] { 0xfd, 0x37, 0x7a, 0x58, 0x5a, 0 })
        || prefix.StartsWith(new byte[] { 0x28, 0xb5, 0x2f, 0xfd }) || prefix.StartsWith("MSCF"u8)
        || prefix.StartsWith("MZ"u8) || prefix.StartsWith(new byte[] { 0x7f, 0x45, 0x4c, 0x46 })
        || prefix.StartsWith(new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 })
        || (prefix.Length >= 262 && prefix.Slice(257, 5).SequenceEqual("ustar"u8));


    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint crc = (uint)i;
        for (int j = 0; j < 8; j++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xEDB88320u : 0u);
        return crc;
    }).ToArray();

    // Conservative ZIP subset: single disk, no ZIP64, encryption, descriptor or unsupported flags/methods.
    // Validate central/local headers before opening compressed entries; never extract.
    private static void ValidateHeaders(FileStream file, CancellationToken token)
    {
        int length = (int)Math.Min(file.Length, 65557);
        byte[] tail = new byte[length];
        file.Position = file.Length - length;
        file.ReadExactly(tail);
        int eocd = -1;
        for (int i = length - 22; i >= 0; i--)
            if (U32(tail, i) == 0x06054b50 && i + 22 + U16(tail, i + 20) == length) { eocd = i; break; }
        if (eocd < 0 || U16(tail, eocd + 4) != 0 || U16(tail, eocd + 6) != 0
            || U16(tail, eocd + 8) != U16(tail, eocd + 10)) throw Bad("Неподдерживаемая структура ZIP.");
        int count = U16(tail, eocd + 10);
        long offset = U32(tail, eocd + 16), size = U32(tail, eocd + 12);
        if (count is 0 or > MaxEntries || offset + size != file.Length - length + eocd)
            throw Bad("Неверный центральный каталог ZIP.");
        long end = offset + size, position = offset;
        var ranges = new List<(long Start, long End)>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (position + 46 > end) throw Bad("Повреждён центральный каталог.");
            file.Position = position;
            byte[] central = new byte[46]; file.ReadExactly(central);
            int flags = U16(central, 8), method = U16(central, 10);
            int name = U16(central, 28), extra = U16(central, 30), comment = U16(central, 32);
            long local = U32(central, 42), compressed = U32(central, 20), uncompressed = U32(central, 24);
            if (U32(central, 0) != 0x02014b50 || (flags & ~0x0806) != 0 || method is not (0 or 8)
                || (method == 0 && (flags & 6) != 0) || U16(central, 34) != 0 || name is 0 or > 241
                || position + 46 + name + extra + comment > end || local + 30 > offset
                || compressed > MaxArchive || uncompressed > MaxEntry)
                throw Bad("Шифрование, потоковые дескрипторы или неподдерживаемая структура ZIP.");
            byte[] centralName = new byte[name]; file.ReadExactly(centralName);
            ValidateExtra(file, extra);
            file.Position = local;
            byte[] header = new byte[30]; file.ReadExactly(header);
            int localName = U16(header, 26), localExtra = U16(header, 28);
            long dataEnd = local + 30 + localName + localExtra + compressed;
            if (U32(header, 0) != 0x04034b50 || U16(header, 6) != flags || U16(header, 8) != method
                || U32(header, 14) != U32(central, 16) || U32(header, 18) != compressed || U32(header, 22) != uncompressed
                || localName != name || dataEnd > offset)
                throw Bad("Несовпадение локального и центрального заголовков ZIP.");
            byte[] localBytes = new byte[localName]; file.ReadExactly(localBytes);
            ValidateExtra(file, localExtra);
            if (!localBytes.SequenceEqual(centralName) || ranges.Any(r => local < r.End && dataEnd > r.Start))
                throw Bad("Неверное имя или пересечение записей ZIP.");
            ranges.Add((local, dataEnd));
            position += 46 + name + extra + comment;
        }
        if (position != end) throw Bad("Лишние данные в центральном каталоге.");
        long expected = 0;
        foreach (var range in ranges.OrderBy(r => r.Start))
        {
            if (range.Start != expected) throw Bad("Преамбула или скрытые данные между записями ZIP.");
            expected = range.End;
        }
        if (expected != offset) throw Bad("Лишние данные перед центральным каталогом.");
    }

    private static void ValidateExtra(FileStream file, int length)
    {
        byte[] fields = new byte[length];
        file.ReadExactly(fields);
        for (int position = 0; position < length;)
        {
            if (position + 4 > length) throw Bad("Повреждённое дополнительное поле ZIP.");
            int kind = U16(fields, position), bytes = U16(fields, position + 2);
            position += 4;
            if (kind is 0x0001 or 0x7075 || position + bytes > length)
                throw Bad("ZIP64 или неоднозначное имя в дополнительном поле ZIP.");
            position += bytes;
        }
    }


    private static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));
    private static uint U32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    private static InvalidDataException Bad(string message) => new(message);
}

public sealed partial class Preparation
{
    public ArchivePreview PreviewArchive(string archive, string componentId, CancellationToken token = default) =>
        ArchiveInspector.Inspect(archive, componentId, Game, token: token);
}
