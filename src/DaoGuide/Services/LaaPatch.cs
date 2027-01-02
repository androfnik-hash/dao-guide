using System.Buffers.Binary;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DaoGuide;

// IMAGE_FILE_LARGE_ADDRESS_AWARE (0x0020), Microsoft PE/COFF specification.
// Reference utility: https://ntcore.com/software/4gb-patch/ (not downloaded or bundled).
internal sealed record LaaPlan(string Path, long Bytes, string OriginalSha256, string PatchedSha256, bool AlreadyEnabled, PackageFileSafety.Identity? FileIdentity = null);

internal sealed class LaaPatch(Preparation prep)
{
    internal const string Source = "https://ntcore.com/software/4gb-patch/";
    internal const string Specification = "https://learn.microsoft.com/en-us/windows/win32/debug/pe-format";
    private const int MaxExe = 128 * 1024 * 1024;
    private const int MaxRecord = 65536;
    private static readonly object Gate = new();
    private sealed record Journal(string Id, LaaPlan Plan, PackageFileSafety.Identity Original,
        PackageFileSafety.Identity Stage, PackageFileSafety.Identity? Patched, string State);
    private sealed record Envelope(string Data, string Mac);
    private sealed record Snapshot(LaaPlan Plan, byte[] Before, byte[] After, PackageFileSafety.Identity Identity);

    private string Target => Preparation.SafePath(Path.Combine(prep.Game, "bin_ship", "DAOrigins.exe"));
    private string History => Preparation.SafePath(Path.Combine(prep.PackageStore, "laa-transactions"));
    private string StageRoot(string id) => Preparation.SafePath(Path.Combine(Path.GetDirectoryName(prep.Game)!,
        ".DaoGuide-LAA-" + CheckedId(id)));
    private string RecordPath(string id) => Preparation.SafePath(Path.Combine(History, CheckedId(id) + ".json"));
    private static string CheckedId(string id) => Guid.TryParseExact(id, "N", out _) ? id : throw Bad("Неверный ID операции.");
    private static InvalidDataException Bad(string message) => new(message);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static PackageOutcome Block(string message, string? id = null) => new(PackageResult.Blocked, id, message);
    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or NotSupportedException or JsonException or CryptographicException or FormatException or DllNotFoundException or EntryPointNotFoundException
        or System.ComponentModel.Win32Exception;

    private void CheckReady()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem)
            throw Bad("Для 4GB требуется 64-разрядная Windows.");
        if (prep.IsGameRunning) throw Bad("Закройте игру и её настройки.");
        if (!string.Equals(Path.GetFileName(Target), "DAOrigins.exe", StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(Path.GetDirectoryName(Target)), "bin_ship", StringComparison.OrdinalIgnoreCase))
            throw Bad("Разрешён только bin_ship/DAOrigins.exe выбранной игры.");
        foreach (var path in new[] { Target, History, Path.GetDirectoryName(prep.Game)! })
        {
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                throw Bad("Для операции необходимы локальные тома NTFS.");
        }
        if (Overlaps(prep.PackageStore, prep.Game) || Overlaps(prep.PackageStore, prep.Documents))
            throw Bad("Хранилище журнала должно быть вне игры и документов.");
    }

    private static bool Overlaps(string a, string b) =>
        a.Equals(b, StringComparison.OrdinalIgnoreCase)
        || a.StartsWith(Path.TrimEndingDirectorySeparator(b) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || b.StartsWith(Path.TrimEndingDirectorySeparator(a) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal LaaPlan Preview()
    {
        lock (Gate)
        {
            CheckReady();
            string target = Target;
            using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(target)!);
            using var file = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            var snapshot = Inspect(file, target);
            pins.Verify();
            return snapshot.Plan;
        }
    }

    private static Snapshot Inspect(FileStream file, string path)
    {
        var identity = PackageFileSafety.Evidence(file.SafeFileHandle, false);
        if (file.Length is < 256 or > MaxExe) throw Bad("Недопустимый размер файла DAOrigins.exe.");
        file.Position = 0;
        var before = new byte[checked((int)file.Length)];
        file.ReadExactly(before);
        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(before.AsSpan(0x3c, 4));
        if (before[0] != (byte)'M' || before[1] != (byte)'Z' || peOffset < 64 || peOffset > before.Length - 248
            || !before.AsSpan(peOffset, 4).SequenceEqual("PE\0\0"u8))
            throw Bad("Повреждён заголовок PE.");
        try
        {
            using var pe = new PEReader(new MemoryStream(before, writable: false));
            var h = pe.PEHeaders;
            var optional = h.PEHeader;
            if (optional == null || !h.IsExe || h.IsDll || h.CoffHeader.Machine != Machine.I386
                || optional.Magic != PEMagic.PE32 || h.CoffHeaderStartOffset != peOffset + 4
                || h.CoffHeader.SizeOfOptionalHeader != 224 || optional.NumberOfRvaAndSizes != 16 || h.SectionHeaders.Length == 0
                || h.CorHeader != null || optional.SizeOfHeaders <= 0 || optional.SizeOfHeaders > before.Length)
                throw Bad("Поддержан только корректный нативный x86 PE32 EXE.");
            foreach (var section in h.SectionHeaders)
            {
                if (section.SizeOfRawData < 0 || section.PointerToRawData < 0
                    || (section.SizeOfRawData != 0 && (long)section.PointerToRawData + section.SizeOfRawData > before.Length))
                    throw Bad("Повреждена таблица секций PE.");
            }
            // Any embedded certificate directory, even malformed/invalid, blocks changes.
            if (optional.CertificateTableDirectory.RelativeVirtualAddress != 0 || optional.CertificateTableDirectory.Size != 0)
                throw Bad("Обнаружена таблица сертификатов; файл не изменяется.");
            LaaSignature.RequireUnsigned(file, path);
            int offset = checked(h.CoffHeaderStartOffset + 18);
            var after = (byte[])before.Clone();
            bool enabled = (before[offset] & 0x20) != 0;
            after[offset] |= 0x20;
            if (PackageFileSafety.Evidence(file.SafeFileHandle, false) != identity
                || PackageFileSafety.Evidence(path, false) != identity)
                throw Bad("Файл изменился после чтения.");
            return new(new(path, before.Length, Hash(before), Hash(after), enabled, identity), before, after, identity);
        }
        catch (BadImageFormatException ex) { throw new InvalidDataException("Некорректный PE.", ex); }
    }

    internal PackageOutcome Apply(LaaPlan approved)
    {
        lock (Gate)
        {
            string? id = null;
            bool intent = false;
            try
            {
                CheckReady();
                string target = Target;
                using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(target)!, Path.GetDirectoryName(prep.Game)!);
                // No other writer can open the retained original handle; DELETE share permits ReplaceFile.
                using var original = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var snapshot = Inspect(original, target);
                if (approved != snapshot.Plan) return Block("Предпросмотр устарел. Повторите проверку.");
                if (approved.AlreadyEnabled) return new(PackageResult.NoChanges, null, "Флаг уже установлен.");
                if ((snapshot.Identity.Attributes & (uint)FileAttributes.ReadOnly) != 0)
                    return Block("DAOrigins.exe доступен только для чтения.");
                if (new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace < snapshot.Before.LongLength * 4 + 16 * 1024 * 1024)
                    return Block("Недостаточно места для резервной копии и временных файлов.");
                EnsureHistory();
                using var historyPins = new PackageFileSafety.ParentPins(History);
                using var guard = LockHistory();
                byte[] key = Key();
                id = Guid.NewGuid().ToString("N");
                string stageRoot = StageRoot(id);
                if (Overlaps(stageRoot, prep.Game) || Overlaps(stageRoot, prep.Documents) || Overlaps(stageRoot, prep.PackageStore))
                    return Block("Небезопасное размещение резервной копии.");
                CreateDirectoryExclusive(stageRoot);
                using var stagePins = new PackageFileSafety.ParentPins(stageRoot);
                string backup = Path.Combine(stageRoot, "original.bin");
                string stage = Path.Combine(stageRoot, "patched.bin");
                string displaced = Path.Combine(stageRoot, "displaced.bin");
                CreateVerified(backup, snapshot.Before);
                var stageId = CreateVerified(stage, snapshot.After);
                var record = new Journal(id, approved, snapshot.Identity, stageId, null, "Prepared");
                historyPins.Verify();
                Save(record, key, initial: true);
                intent = true;
                CheckReady();
                pins.Verify(); stagePins.Verify();
                if (PackageFileSafety.Evidence(target, false) != snapshot.Identity
                    || ReadHash(target, approved.Bytes) != approved.OriginalSha256
                    || PackageFileSafety.Evidence(stage, false) != stageId
                    || ReadHash(stage, approved.Bytes) != approved.PatchedSha256
                    || ReadHash(backup, approved.Bytes) != approved.OriginalSha256)
                    throw Bad("Подмена файла, временной копии или оригинала; операция остановлена.");
                MustBeAbsent(displaced);
                // Windows ReplaceFile is atomic on the selected NTFS volume, but not a CAS on file identity.
                // A hostile process with the same user rights could race the leaf name; post-checks
                // identify ambiguity and preserve the original and displaced objects, not magically prevent it.
                File.Replace(stage, target, displaced, ignoreMetadataErrors: false);
                pins.Verify(); stagePins.Verify();
                var patched = PackageFileSafety.Evidence(target, false);
                if (!SameObject(patched, stageId)
                    || ReadHash(target, approved.Bytes) != approved.PatchedSha256
                    || ReadHash(displaced, approved.Bytes) != approved.OriginalSha256
                    || PackageFileSafety.Evidence(displaced, false) != snapshot.Identity)
                    throw Bad("Итог замены не подтверждён; сохранены оригинал и журнал.");
                historyPins.Verify();
                Save(record with { Patched = patched, State = "Committed" }, key);
                return new(PackageResult.Committed, id, "Флаг LAA установлен; оригинал сохранён и проверен.");
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                return new(intent ? PackageResult.NeedsRecovery : PackageResult.Blocked, id,
                    ex.Message + (intent ? " Проверьте ID операции и резервную копию; повторная запись не выполнялась." : ""));
            }
        }
    }

    internal PackageOutcome Rollback(string transactionId)
    {
        lock (Gate)
        {
            bool intent = false;
            try
            {
                CheckReady();
                string id = CheckedId(transactionId);
                using var historyPins = new PackageFileSafety.ParentPins(History);
                using var guard = LockHistory();
                byte[] key = Key(create: false);
                var record = Load(id, key);
                string target = Target;
                if (record.Plan.Path != target || record.State != "Committed" || record.Patched == null
                    || record.Plan.AlreadyEnabled || record.Plan.OriginalSha256 == record.Plan.PatchedSha256)
                    return Block("Операция не подходит для отката.", id);
                string stageRoot = StageRoot(id);
                using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(target)!, stageRoot);
                using var current = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var snapshot = Inspect(current, target);
                if (!snapshot.Plan.AlreadyEnabled || snapshot.Plan.OriginalSha256 != record.Plan.PatchedSha256
                    || snapshot.Identity != record.Patched)
                    return Block("Файл после установки изменён; откат запрещён.", id);
                string original = Path.Combine(stageRoot, "original.bin");
                string old = Path.Combine(stageRoot, "displaced.bin");
                byte[] before = ReadExact(original, record.Plan.Bytes);
                if (Hash(before) != record.Plan.OriginalSha256 || ReadHash(old, record.Plan.Bytes) != record.Plan.OriginalSha256
                    || PackageFileSafety.Evidence(old, false) != record.Original)
                    return Block("Резервная копия не совпадает; откат запрещён.", id);
                // Verify that the backup's expected one-bit transform equals the original patch plan.
                using (var backupFile = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var backup = Inspect(backupFile, original);
                    if (backup.Plan.AlreadyEnabled || backup.Plan.PatchedSha256 != record.Plan.PatchedSha256
                        || backup.Plan.OriginalSha256 != record.Plan.OriginalSha256)
                        return Block("Резервная копия не соответствует плану.", id);
                }
                string restore = Path.Combine(stageRoot, "restore-" + Guid.NewGuid().ToString("N") + ".bin");
                string quarantined = Path.Combine(stageRoot, "rolled-back-" + Guid.NewGuid().ToString("N") + ".bin");
                var restoreIdentity = CreateVerified(restore, before);
                historyPins.Verify();
                Save(record with { State = "RollbackPrepared" }, key);
                intent = true;
                CheckReady();
                pins.Verify();
                if (PackageFileSafety.Evidence(target, false) != record.Patched
                    || ReadHash(target, record.Plan.Bytes) != record.Plan.PatchedSha256
                    || PackageFileSafety.Evidence(restore, false) != restoreIdentity
                    || ReadHash(restore, record.Plan.Bytes) != record.Plan.OriginalSha256)
                    throw Bad("Подмена файла или копии; откат остановлен.");
                MustBeAbsent(quarantined);
                File.Replace(restore, target, quarantined, ignoreMetadataErrors: false);
                pins.Verify();
                if (!SameObject(PackageFileSafety.Evidence(target, false), restoreIdentity)
                    || ReadHash(target, record.Plan.Bytes) != record.Plan.OriginalSha256
                    || ReadHash(quarantined, record.Plan.Bytes) != record.Plan.PatchedSha256
                    || PackageFileSafety.Evidence(quarantined, false) != record.Patched)
                    throw Bad("Откат не подтверждён; сохранены резервная копия и журнал.");
                historyPins.Verify();
                Save(record with { State = "RolledBack" }, key);
                return new(PackageResult.RolledBack, id, "Исходный DAOrigins.exe восстановлен; SHA-256 совпадает.");
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                return new(intent ? PackageResult.NeedsRecovery : PackageResult.Blocked, transactionId, ex.Message);
            }
        }
    }

    private static bool SameObject(PackageFileSafety.Identity a, PackageFileSafety.Identity b)
        => a.Volume == b.Volume && a.IndexHigh == b.IndexHigh && a.IndexLow == b.IndexLow;

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr attrs);
    private static void CreateDirectoryExclusive(string path)
    {
        path = Preparation.SafePath(path);
        if (!CreateDirectoryW(path, IntPtr.Zero))
            throw new IOException("Не удалось создать уникальную папку резервной копии (Win32 " + Marshal.GetLastWin32Error() + ").");
        _ = PackageFileSafety.Evidence(path, true);
    }
    private static PackageFileSafety.Identity CreateVerified(string path, byte[] bytes)
    {
        path = Preparation.SafePath(path);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(true);
        }
        using var check = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var identity = PackageFileSafety.Evidence(check.SafeFileHandle, false);
        if (check.Length != bytes.Length || Convert.ToHexString(SHA256.HashData(check)) != Hash(bytes))
            throw Bad("Контрольная сумма созданного файла не совпала.");
        return identity;
    }
    private static byte[] ReadExact(string path, long expected)
    {
        using var file = new FileStream(Preparation.SafePath(path), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        _ = PackageFileSafety.Evidence(file.SafeFileHandle, false);
        if (expected is < 0 or > MaxExe || file.Length != expected) throw Bad("Размер файла не совпадает с планом.");
        var bytes = new byte[checked((int)expected)];
        file.ReadExactly(bytes);
        return bytes;
    }
    private static string ReadHash(string path, long expected)
    {
        using var file = new FileStream(Preparation.SafePath(path), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var identity = PackageFileSafety.Evidence(file.SafeFileHandle, false);
        if (expected is < 0 or > MaxExe || file.Length != expected) throw Bad("Размер файла не совпадает с планом.");
        string hash = Convert.ToHexString(SHA256.HashData(file));
        if (PackageFileSafety.Evidence(file.SafeFileHandle, false) != identity
            || PackageFileSafety.Evidence(path, false) != identity)
            throw Bad("Файл изменился после чтения.");
        return hash;
    }
    private static void MustBeAbsent(string path)
    {
        path = Preparation.SafePath(path);
        try { _ = File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
        throw Bad("Целевой временный файл уже существует.");
    }

    private void EnsureHistory()
    {
        Directory.CreateDirectory(History);
        _ = PackageFileSafety.Evidence(History, true);
    }
    private FileStream LockHistory()
    {
        string path = Preparation.SafePath(Path.Combine(History, "write.lock"));
        if (!Directory.Exists(History)) throw Bad("Журнал LAA не найден.");
        var handle = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try { _ = PackageFileSafety.Evidence(handle.SafeFileHandle, false); return handle; }
        catch { handle.Dispose(); throw; }
    }
    private byte[] Key(bool create = true)
    {
        string key = Preparation.SafePath(Path.Combine(History, "key.bin"));
        if (!File.Exists(key))
        {
            if (!create) throw Bad("Ключ журнала отсутствует.");
            _ = CreateVerified(key, RandomNumberGenerator.GetBytes(32));
        }
        return ReadExact(key, 32);
    }
    private void Save(Journal record, byte[] key, bool initial = false)
    {
        string path = RecordPath(record.Id);
        var data = JsonSerializer.Serialize(record);
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(new Envelope(data, Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data)))));
        if (raw.Length > MaxRecord) throw Bad("Слишком большой журнал.");
        if (initial) { _ = CreateVerified(path, raw); return; }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        _ = CreateVerified(temp, raw);
        _ = PackageFileSafety.Evidence(path, false);
        File.Replace(temp, path, null, ignoreMetadataErrors: false);
    }
    private Journal Load(string id, byte[] key)
    {
        using var file = new FileStream(RecordPath(id), FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = PackageFileSafety.Evidence(file.SafeFileHandle, false);
        if (file.Length is <= 0 or > MaxRecord) throw Bad("Недопустимый размер журнала.");
        var envelope = JsonSerializer.Deserialize<Envelope>(file) ?? throw Bad("Журнал повреждён.");
        if (envelope.Mac == null || envelope.Data == null) throw Bad("Журнал повреждён.");
        byte[] mac = Convert.FromHexString(envelope.Mac);
        if (!CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(envelope.Data))))
            throw Bad("Подлинность журнала не подтверждена.");
        var record = JsonSerializer.Deserialize<Journal>(envelope.Data) ?? throw Bad("Журнал повреждён.");
        if (record.Id != id || record.Plan == null || record.Original == null || record.Stage == null)
            throw Bad("Журнал не соответствует ID.");
        return record;
    }
}