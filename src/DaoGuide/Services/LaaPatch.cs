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

internal enum LaaCheckpoint { BeforeApplyReplace, AfterApplyReplace, BeforeRollbackReplace, AfterRollbackReplace }
internal sealed record LaaRecovery(string Id, PackageResult State, string Message, string BackupPath, bool CanRollback);

internal sealed class LaaPatch(Preparation prep)
{
    internal const string Source = "https://ntcore.com/software/4gb-patch/";
    internal const string Specification = "https://learn.microsoft.com/en-us/windows/win32/debug/pe-format";
    private const int MaxExe = 128 * 1024 * 1024;
    private const int MaxRecord = 65536;
    private static readonly object Gate = new();
    private Action<LaaCheckpoint>? fault = null;
#if DAO_GUIDE_TESTS
    internal static LaaPatch ForTests(Preparation prep, Action<LaaCheckpoint> fault) => new(prep) { fault = fault };
#endif
    private sealed record Journal(string Id, LaaPlan Plan, PackageFileSafety.Identity Original,
        PackageFileSafety.Identity Stage, PackageFileSafety.Identity? Patched, string State,
        PackageFileSafety.Identity? Backup = null, PackageFileSafety.Identity? StageDirectory = null,
        PackageFileSafety.Identity? TargetParent = null, PackageFileSafety.Identity? Restore = null,
        PackageFileSafety.Identity? Restored = null, string? OriginalSecurity = null);
    private sealed record Resolved(LaaRecovery Report, PackageFileSafety.Identity? Patched = null, bool RollbackPending = false);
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

    private void CheckReady(bool requireStopped = true)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem)
            throw Bad("Для 4GB требуется 64-разрядная Windows.");
        if (requireStopped && prep.IsGameRunning) throw Bad("Закройте игру и её настройки.");
        if (!string.Equals(Path.GetFileName(Target), "DAOrigins.exe", StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(Path.GetDirectoryName(Target)), "bin_ship", StringComparison.OrdinalIgnoreCase))
            throw Bad("Разрешён только bin_ship/DAOrigins.exe выбранной игры.");
        var gameParent = Path.GetDirectoryName(prep.Game) ?? throw Bad("Игра не должна находиться в корне тома.");
        foreach (var path in new[] { Target, History, gameParent, prep.Documents })
        {
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                throw Bad("Для операции необходимы локальные тома NTFS.");
        }
        // Lexical overlap checks alone miss NTFS 8.3 aliases. Verify every existing
        // ancestor uses its real long name (case-insensitive but unambiguous).
        VerifyAncestors(Target);
        VerifyAncestors(prep.Documents);
        VerifyAncestors(prep.PackageStore);
        ValidateLayout();
    }

    private static void VerifyAncestors(string path)
    {
        path = Preparation.SafePath(path);
        string root = Path.GetPathRoot(path)!;
        string parent = root; bool exists = true;
        foreach (var name in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (name != name.TrimEnd(' ', '.') || name.StartsWith(' ') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw Bad("Неоднозначное имя Windows.");
            string current = Path.Combine(parent, name);
            if (!exists) { parent = current; continue; }
            try { _ = File.GetAttributes(current); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { exists = false; parent = current; continue; } // Validate remaining names even if missing.
            int exact = Directory.EnumerateFileSystemEntries(parent)
                .Count(entry => string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase));
            if (exact != 1) throw Bad("Короткое имя 8.3 или неоднозначный путь Windows. Укажите полный обычный путь.");
            parent = current;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    // Drive letters, including SUBST aliases, are not physical identities. Resolve the
    // deepest existing directory to its volume-GUID path, then append validated missing names.
    private static string CanonicalDirectory(string path)
    {
        path = Preparation.SafePath(path);
        VerifyAncestors(path);
        var suffix = new Stack<string>();
        string? existing = path;
        while (existing != null && IsAbsent(existing))
        {
            suffix.Push(Path.GetFileName(existing));
            existing = Path.GetDirectoryName(existing);
        }
        if (existing == null) throw Bad("Нет доступной родительской папки.");
        using var handle = PackageFileSafety.OpenMetadata(existing, true, pin: true);
        var identity = PackageFileSafety.Evidence(handle, true);
        var buffer = new StringBuilder(32768);
        uint size = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 1); // VOLUME_NAME_GUID, FILE_NAME_NORMALIZED
        if (size == 0 || size >= buffer.Capacity || PackageFileSafety.Evidence(existing, true) != identity)
            throw Bad("Не удалось подтвердить физический путь NTFS.");
        string canonical = buffer.ToString();
        _ = VolumeName(canonical);
        foreach (string part in suffix) canonical = canonical.TrimEnd('\\') + "\\" + part;
        return canonical.TrimEnd('\\');
    }

    private static string VolumeName(string canonical)
    {
        const string prefix = @"\\?\Volume{";
        if (!canonical.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw Bad("Требуется локальный том с идентификатором GUID.");
        int end = canonical.IndexOf('}', prefix.Length);
        if (end < 0 || !Guid.TryParseExact(canonical[prefix.Length..end], "D", out _)
            || (end + 1 < canonical.Length && canonical[end + 1] != '\\'))
            throw Bad("Не подтверждён идентификатор тома NTFS.");
        return canonical[..(end + 1)];
    }

    private void ValidateLayout(string? stage = null)
    {
        string game = CanonicalDirectory(prep.Game), docs = CanonicalDirectory(prep.Documents),
            store = CanonicalDirectory(prep.PackageStore);
        if (Overlaps(game, docs) || Overlaps(game, store) || Overlaps(docs, store))
            throw Bad("Физические папки игры, документов и журнала не должны пересекаться.");
        var gameParent = Path.GetDirectoryName(prep.Game) ?? throw Bad("Игра не должна находиться в корне тома.");
        string parent = CanonicalDirectory(gameParent);
        if (!VolumeName(game).Equals(VolumeName(parent), StringComparison.OrdinalIgnoreCase)
            || PackageFileSafety.Evidence(prep.Game, true).Volume != PackageFileSafety.Evidence(gameParent, true).Volume)
            throw Bad("Временная папка должна находиться на томе игры.");
        if (stage == null) return;
        string staged = CanonicalDirectory(stage);
        if (!VolumeName(staged).Equals(VolumeName(game), StringComparison.OrdinalIgnoreCase)
            || Overlaps(staged, game) || Overlaps(staged, docs) || Overlaps(staged, store))
            throw Bad("Физическое размещение резервной папки небезопасно.");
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
            string checkpoint = "check-ready";
            try
            {
                CheckReady();
                string target = Target;
                checkpoint = "pin-target-parents";
                using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(target)!, Path.GetDirectoryName(prep.Game)!);
                // No other writer can open the retained original handle; DELETE share permits ReplaceFile.
                checkpoint = "open-original";
                using var original = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                checkpoint = "inspect-original";
                var snapshot = Inspect(original, target);
                var originalDescription = LaaSecurity.Capture(original.SafeFileHandle);
                string originalSecurity = originalDescription.Fingerprint;
                if (approved != snapshot.Plan) return Block("Предпросмотр устарел. Повторите проверку.");
                if (approved.AlreadyEnabled) return new(PackageResult.NoChanges, null, "Флаг уже установлен.");
                if ((snapshot.Identity.Attributes & (uint)FileAttributes.ReadOnly) != 0)
                    return Block("DAOrigins.exe доступен только для чтения.");
                if (new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace < snapshot.Before.LongLength * 4 + 16 * 1024 * 1024)
                    return Block("Недостаточно места для резервной копии и временных файлов.");
                checkpoint = "create-history";
                EnsureHistory();
                checkpoint = "pin-history";
                using var historyPins = new PackageFileSafety.ParentPins(History);
                checkpoint = "lock-history";
                using var guard = LockHistory();
                checkpoint = "journal-key";
                byte[] key = Key();
                id = Guid.NewGuid().ToString("N");
                string stageRoot = StageRoot(id);
                checkpoint = "stage-layout";
                ValidateLayout(stageRoot);
                checkpoint = "create-stage";
                CreateDirectoryExclusive(stageRoot);
                checkpoint = "pin-stage";
                using var stagePins = new PackageFileSafety.ParentPins(stageRoot);
                string backup = Path.Combine(stageRoot, "original.bin");
                string stage = Path.Combine(stageRoot, "patched.bin");
                string displaced = Path.Combine(stageRoot, "displaced.bin");
                checkpoint = "write-backup";
                var backupId = CreateVerified(backup, snapshot.Before);
                checkpoint = "write-replacement";
                var stageId = CreateVerified(stage, snapshot.After);
                checkpoint = "prepare-replacement-security";
                stageId = LaaSecurity.PrepareReplacement(original.SafeFileHandle, stage, originalSecurity, stageId);
                checkpoint = "record-intent";
                var record = new Journal(id, approved, snapshot.Identity, stageId, null, "Prepared", backupId,
                    PackageFileSafety.Evidence(stageRoot, true), PackageFileSafety.Evidence(Path.GetDirectoryName(target)!, true), OriginalSecurity: originalSecurity);
                historyPins.Verify();
                Save(record, key, initial: true);
                intent = true;
                CheckReady();
                pins.Verify(); stagePins.Verify();
                checkpoint = "stage-layout";
                ValidateLayout(stageRoot);
                checkpoint = "verify-before-replace";
                if (PackageFileSafety.Evidence(target, false) != snapshot.Identity
                    || ReadHash(target, approved.Bytes) != approved.OriginalSha256
                    || PackageFileSafety.Evidence(stage, false) != stageId
                    || ReadHash(stage, approved.Bytes) != approved.PatchedSha256
                    || LaaSecurity.Fingerprint(stage) != originalSecurity || LaaSecurity.Fingerprint(original.SafeFileHandle) != originalSecurity
                    || ReadHash(backup, approved.Bytes) != approved.OriginalSha256 || PackageFileSafety.Evidence(backup, false) != backupId)
                    throw Bad("Подмена файла, временной копии или оригинала; операция остановлена.");
                MustBeAbsent(displaced);
                // Windows ReplaceFile is atomic on the selected NTFS volume, but not a CAS on file identity.
                // A hostile process with the same user rights could race the leaf name; post-checks
                // identify ambiguity and preserve the original and displaced objects, not magically prevent it.
                checkpoint = "replace-file";
                fault?.Invoke(LaaCheckpoint.BeforeApplyReplace);
                File.Replace(stage, target, displaced, ignoreMetadataErrors: false);
                fault?.Invoke(LaaCheckpoint.AfterApplyReplace);
                checkpoint = "pin-and-layout-check-after-replace";
                pins.Verify(); stagePins.Verify();
                checkpoint = "stage-layout";
                ValidateLayout(stageRoot);
                checkpoint = "target-evidence-after-replace";
                var patched = PackageFileSafety.Evidence(target, false);
                checkpoint = "verify-replacement-identity";
                if (!SameObject(patched, stageId)) throw Bad("Идентичность установленного файла не совпала.");
                checkpoint = "verify-replacement-security";
                var targetDescription = LaaSecurity.Capture(target);
                if (targetDescription.Fingerprint != originalSecurity)
                {
                    checkpoint += ":" + LaaSecurity.Difference(originalDescription, targetDescription);
                    throw Bad("Метаданные безопасности установленного файла не совпали.");
                }
                checkpoint = "verify-replacement-attributes";
                if (patched.Attributes != snapshot.Identity.Attributes) throw Bad("Атрибуты установленного файла не совпали.");
                checkpoint = "verify-replacement-hash";
                if (ReadHash(target, approved.Bytes) != approved.PatchedSha256) throw Bad("SHA-256 установленного файла не совпал.");
                checkpoint = "verify-displaced-hash";
                if (ReadHash(displaced, approved.Bytes) != approved.OriginalSha256) throw Bad("SHA-256 исходного перемещённого файла не совпал.");
                checkpoint = "verify-displaced-identity";
                var oldIdentity = PackageFileSafety.Evidence(displaced, false);
                if (!SameObject(oldIdentity, snapshot.Identity) || oldIdentity.Attributes != snapshot.Identity.Attributes
                    || LaaSecurity.Fingerprint(displaced) != originalSecurity)
                {
                    if (!SameObject(oldIdentity, snapshot.Identity)) checkpoint = "verify-displaced-file-id";
                    else if (LaaSecurity.Fingerprint(displaced) != originalSecurity) checkpoint = "verify-displaced-security";
                    else if (oldIdentity.Attributes != snapshot.Identity.Attributes) checkpoint = "verify-displaced-attributes";
                    throw Bad("Идентичность исходного перемещённого файла не совпала.");
                }
                historyPins.Verify();
                checkpoint = "save-committed";
                Save(record with { Patched = patched, State = "Committed" }, key);
                return new(PackageResult.Committed, id, "Флаг LAA установлен; оригинал сохранён и проверен.");
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                return new(intent ? PackageResult.NeedsRecovery : PackageResult.Blocked, id,
                    ex.Message + $" [LAA:{checkpoint};{ex.GetType().Name};0x{ex.HResult:X8}]" + (intent ? " Проверьте ID операции и резервную копию; повторная запись не выполнялась." : ""));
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
                var resolved = Resolve(record);
                if (resolved.Report.State != PackageResult.Committed || !resolved.Report.CanRollback || resolved.Patched == null)
                    return Block(resolved.Report.Message, id);
                record = record with { Patched = resolved.Patched };
                string stageRoot = StageRoot(id);
                using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(target)!, stageRoot);
                if (PackageFileSafety.Evidence(stageRoot, true) != record.StageDirectory
                    || PackageFileSafety.Evidence(Path.GetDirectoryName(target)!, true) != record.TargetParent)
                    return Block("Родительские папки изменились после сверки.", id);
                using var current = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var snapshot = Inspect(current, target);
                if (!snapshot.Plan.AlreadyEnabled || snapshot.Plan.OriginalSha256 != record.Plan.PatchedSha256
                    || snapshot.Identity != record.Patched)
                    return Block("Файл после установки изменён; откат запрещён.", id);
                string original = Path.Combine(stageRoot, "original.bin");
                string old = Path.Combine(stageRoot, "displaced.bin");
                byte[] before = ReadExact(original, record.Plan.Bytes);
                if (Hash(before) != record.Plan.OriginalSha256 || PackageFileSafety.Evidence(original, false) != record.Backup || ReadHash(old, record.Plan.Bytes) != record.Plan.OriginalSha256
                    || !MovedMatches(old, record.Original, record.Plan.Bytes, record.Plan.OriginalSha256, record.OriginalSecurity!))
                    return Block("Резервная копия не совпадает; откат запрещён.", id);
                // Verify that the backup's expected one-bit transform equals the original patch plan.
                using (var backupFile = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var backup = Inspect(backupFile, original);
                    if (backup.Plan.AlreadyEnabled || backup.Plan.PatchedSha256 != record.Plan.PatchedSha256
                        || backup.Plan.OriginalSha256 != record.Plan.OriginalSha256)
                        return Block("Резервная копия не соответствует плану.", id);
                }
                string restore = Path.Combine(stageRoot, "restore.bin");
                string quarantined = Path.Combine(stageRoot, "rolled-back.bin");
                PackageFileSafety.Identity restoreIdentity;
                if (resolved.RollbackPending)
                    restoreIdentity = record.Restore ?? throw Bad("Нет идентичности подготовленной копии.");
                else
                {
                    restoreIdentity = CreateVerified(restore, before);
                    using var originalMetadata = PackageFileSafety.OpenMetadata(old, false, pin: true);
                    if (!SameObject(PackageFileSafety.Evidence(originalMetadata, false), record.Original))
                        throw Bad("Идентичность исходного файла изменена.");
                    restoreIdentity = LaaSecurity.PrepareReplacement(originalMetadata, restore, record.OriginalSecurity!, restoreIdentity);
                }
                record = record with { State = "RollbackPrepared", Restore = restoreIdentity };
                historyPins.Verify();
                Save(record, key);
                intent = true;
                CheckReady();
                pins.Verify();
                if (PackageFileSafety.Evidence(target, false) != record.Patched
                    || ReadHash(target, record.Plan.Bytes) != record.Plan.PatchedSha256
                    || PackageFileSafety.Evidence(restore, false) != restoreIdentity
                    || ReadHash(restore, record.Plan.Bytes) != record.Plan.OriginalSha256
                    || LaaSecurity.Fingerprint(restore) != record.OriginalSecurity)
                    throw Bad("Подмена файла или копии; откат остановлен.");
                ValidateLayout(stageRoot);
                MustBeAbsent(quarantined);
                fault?.Invoke(LaaCheckpoint.BeforeRollbackReplace);
                File.Replace(restore, target, quarantined, ignoreMetadataErrors: false);
                fault?.Invoke(LaaCheckpoint.AfterRollbackReplace);
                pins.Verify();
                var restored = PackageFileSafety.Evidence(target, false);
                if (!AfterReplacement(restored, restoreIdentity, record.Patched!, target, record.OriginalSecurity!)
                    || ReadHash(target, record.Plan.Bytes) != record.Plan.OriginalSha256
                    || ReadHash(quarantined, record.Plan.Bytes) != record.Plan.PatchedSha256
                    || !MovedMatches(quarantined, record.Patched!, record.Plan.Bytes, record.Plan.PatchedSha256, record.OriginalSecurity!))
                    throw Bad("Откат не подтверждён; сохранены резервная копия и журнал.");
                historyPins.Verify();
                Save(record with { State = "RolledBack", Restored = restored }, key);
                return new(PackageResult.RolledBack, id, "Исходный DAOrigins.exe восстановлен; SHA-256 совпадает.");
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                return new(intent ? PackageResult.NeedsRecovery : PackageResult.Blocked, transactionId, ex.Message);
            }
        }
    }

        internal LaaRecovery Inspect(string transactionId)
    {
        lock (Gate)
        {
            string backup = "";
            try
            {
                CheckReady(requireStopped: false);
                string id = CheckedId(transactionId);
                backup = Path.Combine(StageRoot(id), "original.bin");
                using var pins = new PackageFileSafety.ParentPins(History);
                using var guard = ReadHistoryLock();
                var record = Load(id, Key(create: false));
                if (record.Plan.Path != Target) throw Bad("Журнал относится к другой игре.");
                var result = Resolve(record);
                pins.Verify();
                return result.Report;
            }
            catch (Exception ex) when (Recoverable(ex))
            { return new(transactionId, PackageResult.NeedsRecovery, ex.Message + " Файлы не перемещены.", backup, false); }
        }
    }

    internal IReadOnlyList<LaaRecovery> List()
    {
        lock (Gate)
        {
            try
            {
                CheckReady(requireStopped: false);
                if (IsAbsent(History)) return [];
                using var pins = new PackageFileSafety.ParentPins(History);
                using var guard = ReadHistoryLock();
                byte[] key = Key(create: false);
                var results = new List<LaaRecovery>();
                var files = Directory.EnumerateFiles(History, "*.json").Take(257).ToArray();
                if (files.Length > 256)
                    throw Bad("Слишком много журналов LAA. Введите ID операции вручную.");
                foreach (string file in files.OrderByDescending(f => f, StringComparer.Ordinal))
                {
                    string id = Path.GetFileNameWithoutExtension(file);
                    if (!Guid.TryParseExact(id, "N", out _)) continue;
                    try
                    {
                        var record = Load(id, key);
                        if (record.Plan.Path != Target) continue;
                        results.Add(Resolve(record).Report);
                    }
                    catch (Exception ex) when (Recoverable(ex))
                    { results.Add(new(id, PackageResult.NeedsRecovery, ex.Message + " Файлы не перемещены.", "", false)); }
                }
                pins.Verify();
                return results;
            }
            catch (Exception ex) when (Recoverable(ex))
            { return [new("", PackageResult.NeedsRecovery, ex.Message, "", false)]; }
        }
    }

    private FileStream ReadHistoryLock()
    {
        // Read-only: never create a lock, key, directory, journal or staging file.
        var file = new FileStream(Preparation.SafePath(Path.Combine(History, "write.lock")),
            FileMode.Open, FileAccess.Read, FileShare.Read);
        try { _ = PackageFileSafety.Evidence(file.SafeFileHandle, false); return file; }
        catch { file.Dispose(); throw; }
    }

    private Resolved Resolve(Journal record)
    {
        string target = Target;
        string root = StageRoot(record.Id);
        ValidateLayout(root);
        string backup = Path.Combine(root, "original.bin"), stage = Path.Combine(root, "patched.bin"),
            displaced = Path.Combine(root, "displaced.bin"), restore = Path.Combine(root, "restore.bin"),
            quarantine = Path.Combine(root, "rolled-back.bin");
        Resolved Result(PackageResult state, string message, PackageFileSafety.Identity? patched = null, bool pending = false) =>
            new(new(record.Id, state, message, backup, state == PackageResult.Committed && !prep.IsGameRunning), patched, pending);
        if (record.Plan.Path != target || record.Plan.AlreadyEnabled || record.Plan.FileIdentity != record.Original
            || record.Plan.OriginalSha256 == record.Plan.PatchedSha256 || record.Backup == null
            || record.StageDirectory == null || record.TargetParent == null || record.OriginalSecurity == null)
            return Result(PackageResult.NeedsRecovery, "Журнал не содержит достаточно подтверждённых сведений; ручное восстановление.");
        using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(target)!, root);
        if (PackageFileSafety.Evidence(root, true) != record.StageDirectory
            || PackageFileSafety.Evidence(Path.GetDirectoryName(target)!, true) != record.TargetParent
            || !Matches(backup, record.Backup, record.Plan.Bytes, record.Plan.OriginalSha256))
            return Result(PackageResult.NeedsRecovery, "Резервная папка, папка игры или оригинал изменились; ручное восстановление.");
        var actual = PackageFileSafety.Evidence(target, false);
        string actualHash = ReadHash(target, record.Plan.Bytes);
        bool originalAtTarget = actual == record.Original && actualHash == record.Plan.OriginalSha256;
        bool patchedAtTarget = AfterReplacement(actual, record.Stage, record.Original, target, record.OriginalSecurity)
            && actualHash == record.Plan.PatchedSha256 && (record.Patched == null || record.Patched == actual);
        bool originalDisplaced = MovedMatches(displaced, record.Original, record.Plan.Bytes, record.Plan.OriginalSha256, record.OriginalSecurity);
        bool stageAbsent = IsAbsent(stage), restoreAbsent = IsAbsent(restore), quarantineAbsent = IsAbsent(quarantine);
        Resolved Verified(PackageResult state, string message, PackageFileSafety.Identity? patched = null, bool pending = false)
        {
            pins.Verify();
            if (PackageFileSafety.Evidence(target, false) != actual || ReadHash(target, record.Plan.Bytes) != actualHash
                || !Matches(backup, record.Backup!, record.Plan.Bytes, record.Plan.OriginalSha256))
                return Result(PackageResult.NeedsRecovery, "Файл изменился в ходе сверки.");
            return Result(state, message, patched, pending);
        }
        pins.Verify();

        if (record.State == "Prepared" && restoreAbsent && quarantineAbsent)
        {
            if (originalAtTarget && Matches(stage, record.Stage, record.Plan.Bytes, record.Plan.PatchedSha256) && IsAbsent(displaced))
                return Verified(PackageResult.Prepared, "Остановка до замены. Исходный EXE не изменён; откат не требуется.");
            if (patchedAtTarget && originalDisplaced && stageAbsent)
                return Verified(PackageResult.Committed, "Замена подтверждена после прерывания; доступен явный откат.", actual);
        }
        else if (record.State == "Committed" && record.Patched != null && patchedAtTarget && originalDisplaced && stageAbsent
            && restoreAbsent && quarantineAbsent)
            return Verified(PackageResult.Committed, "Установка подтверждена; доступен явный откат.", actual);
        else if ((record.State is "RollbackPrepared" or "RolledBack") && record.Patched != null
            && record.Restore != null && originalDisplaced && stageAbsent)
        {
            if (record.State == "RollbackPrepared" && patchedAtTarget && quarantineAbsent
                && Matches(restore, record.Restore, record.Plan.Bytes, record.Plan.OriginalSha256))
                return Verified(PackageResult.Committed, "Откат прерван до замены. Можно явно продолжить подтверждённый откат.", actual, true);
            if (restoreAbsent && AfterReplacement(actual, record.Restore, record.Patched, target, record.OriginalSecurity)
                && actualHash == record.Plan.OriginalSha256 && (record.Restored == null || record.Restored == actual)
                && MovedMatches(quarantine, record.Patched, record.Plan.Bytes, record.Plan.PatchedSha256, record.OriginalSecurity))
                return Verified(PackageResult.RolledBack, "Откат подтверждён; исходный EXE восстановлен.");
        }
        return Result(PackageResult.NeedsRecovery, "Состояние файлов неоднозначно или они изменились; никакого переноса. Сохранены копии для ручного восстановления.");
    }

    private static bool IsAbsent(string path)
    {
        path = Preparation.SafePath(path);
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    private static bool Matches(string path, PackageFileSafety.Identity expected, long size, string hash)
    {
        if (IsAbsent(path)) return false;
        return PackageFileSafety.Evidence(path, false) == expected && ReadHash(path, size) == hash
            && PackageFileSafety.Evidence(path, false) == expected;
    }

    // ReplaceFile preserves security/attributes of the displaced destination, but uses the
    // replacement object's identity. Any different metadata is ambiguous, not a success.
    private static bool AfterReplacement(PackageFileSafety.Identity actual, PackageFileSafety.Identity replacement,
        PackageFileSafety.Identity original, string path, string expectedSecurity) => SameObject(actual, replacement)
        && actual.Attributes == original.Attributes && LaaSecurity.Fingerprint(path) == expectedSecurity;

    private static bool MovedMatches(string path, PackageFileSafety.Identity expected, long size, string hash, string security)
    {
        if (IsAbsent(path)) return false;
        var actual = PackageFileSafety.Evidence(path, false);
        return SameObject(actual, expected) && actual.Attributes == expected.Attributes
            && LaaSecurity.Fingerprint(path) == security && ReadHash(path, size) == hash
            && PackageFileSafety.Evidence(path, false) == actual;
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