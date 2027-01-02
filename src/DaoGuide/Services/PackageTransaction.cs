using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DaoGuide;

internal enum PackageResult { Blocked, NoChanges, Prepared, Committed, RolledBack, NeedsRecovery }
internal enum PackageCheckpoint { BeforeInstallIntent, BeforeInstallMove, AfterInstallMove, BeforeRollbackMove, AfterRollbackMove }
internal sealed record PackageOutcome(PackageResult State, string? Id, string Message);

// No production profiles or user-supplied manifest/hash are accepted. Test-only injection is excluded
// from the application build. This deliberately does not enable Apply in the WPF interface.
internal sealed class PackageTransaction
{
    internal const bool ProductionAvailable = false;
    private static readonly object Gate = new();
    private const int MaxJournal = 2 * 1024 * 1024;
    private readonly Preparation prep;
    private readonly VerifiedArchiveProfile? profile = null;
    private readonly Action<PackageCheckpoint>? fault = null;

    internal PackageTransaction(Preparation prep) => this.prep = prep;
#if DAO_GUIDE_TESTS
    private PackageTransaction(Preparation prep, VerifiedArchiveProfile profile, Action<PackageCheckpoint>? fault)
    {
        this.prep = prep;
        this.profile = profile with { Targets = new Dictionary<string,string>(profile.Targets, StringComparer.Ordinal) };
        this.fault = fault;
    }
    internal static PackageTransaction ForTests(Preparation prep, VerifiedArchiveProfile profile, Action<PackageCheckpoint>? fault = null) =>
        new(prep, profile, fault);
#endif

    private enum Operation { Install, Rollback }
    private enum TreeState { Absent, Exact, Blocked }
    private sealed record PlannedFile(string Entry, string Relative, long Bytes, uint Crc, string Sha256);
    private sealed record Plan(string Game, string Component, string ArchiveSha256, PlannedFile[] Files);
    private sealed record DirectoryIdentity(uint Volume, uint IndexHigh, uint IndexLow);
    private sealed record Record(string Id, Plan Plan, bool BeforeAbsent, PackageResult State, Operation Operation, DirectoryIdentity Identity);
    private sealed record Envelope(string Payload, string Mac);
    private sealed record PreparedArchive(FileStream Stream, Plan Plan, string Target) : IDisposable
    {
        public void Dispose() => Stream.Dispose();
    }

    private string History => Path.Combine(prep.PackageStore, "package-transactions");
    private static PackageOutcome Block(string message, string? id = null) => new(PackageResult.Blocked, id, message);
    private static PackageOutcome Report(PackageResult state, string id, string message) => new(state, id, message);

    internal PackageOutcome Install(string archive, string component)
    {
        lock (Gate)
        {
            Record? record = null;
            byte[]? key = null;
            string? id = null;
            FileStream? guard = null;
            bool durable = false;
            try
            {
                using var prepared = Prepare(archive, component);
                CheckReady(prepared.Target, component);
                // NoChanges and conflicts do not create journals or staging.
                var initial = InspectTree(prepared.Target, prepared.Plan);
                if (initial == TreeState.Exact) return new(PackageResult.NoChanges, null, "Полное совпадение; изменений нет.");
                if (initial != TreeState.Absent) return Block("Целевая папка уже существует или небезопасна.");
                CheckStorage(Path.GetDirectoryName(prepared.Target)!);
                EnsureHistory(create: true);
                guard = AcquireLock();
                CheckReady(prepared.Target, component);
                if (InspectTree(prepared.Target, prepared.Plan) != TreeState.Absent)
                    return Block("Целевая папка изменилась; установка отменена.");
                key = ReadKey(create: true);
                id = Guid.NewGuid().ToString("N");
                string tx = TransactionPath(id);
                CreateDirectoryNew(tx);
                string stage = Path.Combine(tx, "stage");
                CreateDirectoryNew(stage);
                record = new(id, prepared.Plan, true, PackageResult.Prepared, Operation.Install, ReadIdentity(stage));
                // Durable intent precedes all staged writes and the atomic non-overwrite move.
                fault?.Invoke(PackageCheckpoint.BeforeInstallIntent);
                SaveRecord(record, key);
                durable = true;
                Stage(prepared, stage);
                if (InspectTree(stage, prepared.Plan) != TreeState.Exact || !SameIdentity(stage, record.Identity))
                    throw new IOException("Содержимое staging не совпало с планом.");
                fault?.Invoke(PackageCheckpoint.BeforeInstallMove);
                CheckReady(prepared.Target, component);
                if (InspectTree(prepared.Target, prepared.Plan) != TreeState.Absent || InspectTree(stage, prepared.Plan) != TreeState.Exact || !SameIdentity(stage, record.Identity))
                    throw new IOException("Цель или staging изменились.");
                CheckSingleLink(prepared.Stream);
                VerifyIntent(record, key);
                Directory.Move(Preparation.SafePath(stage), Preparation.SafePath(prepared.Target));
                fault?.Invoke(PackageCheckpoint.AfterInstallMove);
                if (InspectTree(prepared.Target, prepared.Plan) != TreeState.Exact || !SameIdentity(prepared.Target, record.Identity) || Exists(stage))
                    throw new IOException("Проверка после перемещения не пройдена.");
                SaveRecord(record with { State = PackageResult.Committed }, key, record);
                return Report(PackageResult.Committed, id, "Новый компонент перемещён целиком.");
            }
            catch (Exception ex) when (Expected(ex))
            {
                if (record != null && key != null)
                {
                    if (durable) SaveRecovery(record, key);
                    return Report(PackageResult.NeedsRecovery, record.Id, (durable ? "Операция прервана; сохранены staging и журнал. " : "Операция прервана; создание журнала не подтверждено. ") + ex.Message);
                }
                return id == null ? Block(ex.Message) : Report(PackageResult.NeedsRecovery, id, ex.Message);
            }
            finally { guard?.Dispose(); }
        }
    }

    internal PackageOutcome Rollback(string archive, string component, string id)
    {
        lock (Gate)
        {
            Record? intent = null;
            byte[]? key = null;
            FileStream? guard = null;
            try
            {
                using var prepared = Prepare(archive, component);
                CheckReady(prepared.Target, component);
                CheckStorage(Path.GetDirectoryName(prepared.Target)!);
                EnsureHistory(create: false);
                guard = AcquireLock();
                key = ReadKey(create: false);
                var record = LoadRecord(id, key, prepared.Plan);
                if (record.State != PackageResult.Committed || record.Operation != Operation.Install)
                    return Block("Откат допускается только после подтверждённой установки.", id);
                string tx = TransactionPath(id);
                string quarantine = Path.Combine(tx, "quarantine");
                if (InspectTree(prepared.Target, prepared.Plan) != TreeState.Exact || !SameIdentity(prepared.Target, record.Identity) || Exists(quarantine) || Exists(Path.Combine(tx, "stage")))
                    return Block("Цель изменилась или карантин уже существует; откат запрещён.", id);
                var rollback = record with { State = PackageResult.Prepared, Operation = Operation.Rollback };
                SaveRecord(rollback, key, record);
                intent = rollback;
                fault?.Invoke(PackageCheckpoint.BeforeRollbackMove);
                CheckReady(prepared.Target, component);
                if (InspectTree(prepared.Target, prepared.Plan) != TreeState.Exact || !SameIdentity(prepared.Target, record.Identity) || Exists(quarantine))
                    throw new IOException("Цель или карантин изменились.");
                CheckSingleLink(prepared.Stream);
                VerifyIntent(rollback, key);
                Directory.Move(Preparation.SafePath(prepared.Target), Preparation.SafePath(quarantine));
                fault?.Invoke(PackageCheckpoint.AfterRollbackMove);
                if (InspectTree(quarantine, prepared.Plan) != TreeState.Exact || !SameIdentity(quarantine, record.Identity) || Exists(prepared.Target))
                    throw new IOException("Проверка карантина не пройдена.");
                SaveRecord(rollback with { State = PackageResult.RolledBack }, key, rollback);
                return Report(PackageResult.RolledBack, id, "Компонент перемещён целиком в карантин.");
            }
            catch (Exception ex) when (Expected(ex))
            {
                if (intent != null && key != null)
                {
                    SaveRecovery(intent, key);
                    return Report(PackageResult.NeedsRecovery, id, "Откат прерван; данные сохранены. " + ex.Message);
                }
                return Block(ex.Message, id);
            }
            finally { guard?.Dispose(); }
        }
    }

    // Recovery reconciles durable records and exact on-disk evidence only. Never moves or deletes files.
    internal PackageOutcome Recover(string archive, string component, string id)
    {
        lock (Gate)
        {
            try
            {
                using var prepared = Prepare(archive, component);
                CheckReady(prepared.Target, component);
                CheckStorage(Path.GetDirectoryName(prepared.Target)!);
                EnsureHistory(create: false);
                using var guard = AcquireLock();
                byte[] key = ReadKey(create: false);
                var record = LoadRecord(id, key, prepared.Plan);
                string tx = TransactionPath(id);
                var target = InspectTree(prepared.Target, prepared.Plan);
                var stage = InspectTree(Path.Combine(tx, "stage"), prepared.Plan);
                var quarantine = InspectTree(Path.Combine(tx, "quarantine"), prepared.Plan);
                if (record.Operation == Operation.Install && target == TreeState.Exact && SameIdentity(prepared.Target, record.Identity) &&
                    stage == TreeState.Absent && quarantine == TreeState.Absent &&
                    record.State is PackageResult.Prepared or PackageResult.NeedsRecovery or PackageResult.Committed)
                {
                    if (record.State != PackageResult.Committed) SaveRecord(record with { State = PackageResult.Committed }, key, record);
                    return Report(PackageResult.Committed, id, "Журнал согласован с полной установленной копией.");
                }
                if (record.Operation == Operation.Rollback && target == TreeState.Absent &&
                    quarantine == TreeState.Exact && SameIdentity(Path.Combine(tx, "quarantine"), record.Identity) && stage == TreeState.Absent &&
                    record.State is PackageResult.Prepared or PackageResult.NeedsRecovery or PackageResult.RolledBack)
                {
                    if (record.State != PackageResult.RolledBack) SaveRecord(record with { State = PackageResult.RolledBack }, key, record);
                    return Report(PackageResult.RolledBack, id, "Журнал согласован с полной копией в карантине.");
                }
                SaveRecord(record with { State = PackageResult.NeedsRecovery }, key, record);
                return Report(PackageResult.NeedsRecovery, id, "Состояние не подтверждено; автоматические перемещения запрещены.");
            }
            catch (Exception ex) when (Expected(ex)) { return Block(ex.Message, id); }
        }
    }

    private PreparedArchive Prepare(string archive, string component)
    {
        if (profile == null || component != profile.ComponentId || component is not ("fix-ru" or "ftg"))
            throw new InvalidDataException("Нет проверенного профиля; установка недоступна.");
        if (prep.IsGameRunning) throw new IOException("Закройте игру и её настройки.");
        var file = ArchiveInspector.OpenLocalArchive(archive);
        try
        {
            CheckSingleLink(file);
            var report = ArchiveInspector.InspectRetained(file, component, prep.Game, profile);
            if (!report.VerifiedProfile) throw new InvalidDataException("SHA-256 архива не соответствует доверенному профилю.");
            string scope = Preparation.SafePath(Path.Combine(prep.Game, "packages", "core", "override",
                component == "fix-ru" ? "PatchFixRuDAO" : "FTG_UIMOD"));
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var files = report.Entries.Select(e =>
            {
                string target = Path.GetFullPath(Path.Combine(prep.Game, e.Target ?? throw new InvalidDataException("Нет назначения.")));
                if (!Under(target, scope)) throw new InvalidDataException("Назначение вне компонента.");
                return new PlannedFile(e.Name, Path.GetRelativePath(scope, target), e.Bytes,
                    zip.GetEntry(e.Name)?.Crc32 ?? throw new InvalidDataException("Нет записи ZIP."), e.Sha256);
            }).OrderBy(e => e.Relative, StringComparer.Ordinal).ToArray();
            return new(file, new(prep.Game, component, report.ArchiveSha256, files), scope);
        }
        catch { file.Dispose(); throw; }
    }

    private static bool Under(string path, string root) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private void CheckReady(string target, string component)
    {
        if (prep.IsGameRunning) throw new IOException("Закройте игру и её настройки.");
        string parent = Path.GetDirectoryName(Preparation.SafePath(target))!;
        RequireDirectory(parent);
        string name = component == "fix-ru" ? "PatchFixRuDAO" : "FTG_UIMOD";
        foreach (var root in new[] { prep.Game, prep.Documents })
        foreach (var folder in new[] { "AddIns", Path.Combine("packages", "core", "override") })
        {
            string candidate = Path.Combine(root, folder, name);
            if (!candidate.Equals(target, StringComparison.OrdinalIgnoreCase) && Exists(candidate))
                throw new IOException("Найдена другая копия компонента.");
            if (component == "fix-ru" && Exists(Path.Combine(root, folder, "PatchFixMultiDAO")))
                throw new IOException("Обнаружен альтернативный Patch FixMultiDAO.");
        }
    }

    private void CheckStorage(string gameParent)
    {
        RequireDirectory(prep.PackageStore);
        if (!string.Equals(Path.GetPathRoot(gameParent), Path.GetPathRoot(prep.PackageStore), StringComparison.OrdinalIgnoreCase)
            || ReadIdentity(gameParent).Volume != ReadIdentity(prep.PackageStore).Volume
            || Under(prep.PackageStore, prep.Game) || Under(prep.PackageStore, prep.Documents)
            || Under(prep.Game, prep.PackageStore) || Under(prep.Documents, prep.PackageStore)
            || prep.PackageStore.Equals(prep.Game, StringComparison.OrdinalIgnoreCase)
            || prep.PackageStore.Equals(prep.Documents, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Хранилище staging должно быть вне игры/документов на том же локальном томе.");
    }


    private static void Stage(PreparedArchive archive, string stage)
    {
        archive.Stream.Position = 0;
        using var zip = new ZipArchive(archive.Stream, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var item in archive.Plan.Files)
        {
            string path = Preparation.SafePath(Path.Combine(stage, item.Relative));
            if (!Under(path, stage)) throw new InvalidDataException("Путь staging вне транзакции.");
            Directory.CreateDirectory(Preparation.SafePath(Path.GetDirectoryName(path)!));
            var entry = zip.GetEntry(item.Entry) ?? throw new InvalidDataException("Запись архива не найдена.");
            if (entry.Crc32 != item.Crc) throw new InvalidDataException("CRC записи изменилась.");
            using var output = new FileStream(Preparation.SafePath(path), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            CheckSingleLink(output);
            ArchiveInspector.CopyVerifiedEntry(entry, output, item.Bytes, item.Sha256);
            output.Flush(true);
        }
    }

    private static TreeState InspectTree(string root, Plan plan)
    {
        try
        {
            if (!Exists(root)) return TreeState.Absent;
            RequireDirectory(root);
            var files = plan.Files.ToDictionary(f => f.Relative, StringComparer.Ordinal);
            var dirs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in files.Keys)
                for (string? dir = Path.GetDirectoryName(p); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                    dirs.Add(dir);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var dir))
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(Preparation.SafePath(dir)))
                {
                    var safe = Preparation.SafePath(path);
                    var rel = Path.GetRelativePath(root, safe);
                    if (!Under(safe, root)) return TreeState.Blocked;
                    if (File.GetAttributes(safe).HasFlag(FileAttributes.Directory))
                    {
                        if (!dirs.Remove(rel)) return TreeState.Blocked;
                        pending.Push(safe);
                    }
                    else
                    {
                        if (!files.Remove(rel, out var item)) return TreeState.Blocked;
                        using var stream = new FileStream(safe, FileMode.Open, FileAccess.Read, FileShare.Read);
                        CheckSingleLink(stream);
                        if (stream.Length != item.Bytes || Convert.ToHexString(SHA256.HashData(stream)) != item.Sha256)
                            return TreeState.Blocked;
                    }
                }
            }
            return files.Count == 0 && dirs.Count == 0 ? TreeState.Exact : TreeState.Blocked;
        }
        catch (Exception ex) when (Expected(ex)) { return TreeState.Blocked; }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(Preparation.SafePath(path)); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
    private static void RequireDirectory(string path)
    {
        if (!File.GetAttributes(Preparation.SafePath(path)).HasFlag(FileAttributes.Directory))
            throw new IOException("Не найдена безопасная папка.");
    }
    private static void CreateDirectoryNew(string path)
    {
        if (Exists(path)) throw new IOException("Папка уже существует.");
        Directory.CreateDirectory(Preparation.SafePath(path));
        RequireDirectory(path);
    }

    private void EnsureHistory(bool create)
    {
        if (create && !Exists(History)) CreateDirectoryNew(History);
        RequireDirectory(History);
    }
    private FileStream AcquireLock()
    {
        var stream = new FileStream(Preparation.SafePath(Path.Combine(History, "package.lock")),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try { CheckSingleLink(stream); return stream; }
        catch { stream.Dispose(); throw; }
    }
    private string TransactionPath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _) || id.Length != 32)
            throw new InvalidDataException("Неверный ID транзакции.");
        return Preparation.SafePath(Path.Combine(History, id));
    }

    // An app-owned random key detects journal edits. This is not a boundary against a hostile process
    // running as the same user with access to both key and journal; production remains disabled.
    private byte[] ReadKey(bool create)
    {
        string path = Preparation.SafePath(Path.Combine(History, "journal.key"));
        if (create && !Exists(path)) DurableNew(path, RandomNumberGenerator.GetBytes(32));
        byte[] key = ReadBounded(path, 32);
        if (key.Length != 32) throw new InvalidDataException("Повреждён ключ журнала.");
        return key;
    }
    private void SaveRecovery(Record previous, byte[] key)
    {
        try { SaveRecord(previous with { State = PackageResult.NeedsRecovery }, key, previous); }
        catch (Exception ex) when (Expected(ex)) { /* Keep the last durable intent and all on-disk evidence. */ }
    }


    private void VerifyIntent(Record previous, byte[] key)
    {
        var actual = LoadRecord(previous.Id, key, previous.Plan);
        if (actual.State != previous.State || actual.Operation != previous.Operation || actual.Identity != previous.Identity)
            throw new InvalidDataException("Состояние журнала изменилось.");
    }


    private void SaveRecord(Record record, byte[] key, Record? previous = null)
    {
        string tx = TransactionPath(record.Id);
        RequireDirectory(tx);
        string path = Preparation.SafePath(Path.Combine(tx, "journal.json"));
        if (previous == null)
        {
            if (Exists(path)) throw new IOException("Журнал уже существует.");
        }
        else
        {
            VerifyIntent(previous, key);
        }
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(record);
        byte[] envelope = JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(payload),
            Convert.ToHexString(HMACSHA256.HashData(key, payload))));
        if (envelope.Length > MaxJournal) throw new InvalidDataException("Журнал слишком велик.");
        string temp = Preparation.SafePath(Path.Combine(tx, Guid.NewGuid().ToString("N") + ".pending"));
        DurableNew(temp, envelope);
        File.Move(temp, Preparation.SafePath(path), overwrite: previous != null);
    }
    private Record LoadRecord(string id, byte[] key, Plan expected)
    {
        string path = Preparation.SafePath(Path.Combine(TransactionPath(id), "journal.json"));
        Envelope box = JsonSerializer.Deserialize<Envelope>(ReadBounded(path, MaxJournal)) ?? throw new InvalidDataException("Нет журнала.");
        byte[] data = Convert.FromBase64String(box.Payload);
        byte[] mac = Convert.FromHexString(box.Mac);
        if (!CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(key, data)))
            throw new InvalidDataException("Целостность журнала нарушена.");
        var r = JsonSerializer.Deserialize<Record>(data) ?? throw new InvalidDataException("Журнал повреждён.");
        if (r.Id != id || !r.BeforeAbsent || r.Plan == null || r.Identity == null || r.Plan.Game != expected.Game
            || r.Plan.Component != expected.Component || r.Plan.ArchiveSha256 != expected.ArchiveSha256
            || r.Plan.Files == null || !r.Plan.Files.SequenceEqual(expected.Files)
            || r.State is not (PackageResult.Prepared or PackageResult.Committed or PackageResult.RolledBack or PackageResult.NeedsRecovery)
            || r.Operation is not (Operation.Install or Operation.Rollback))
            throw new InvalidDataException("Журнал не соответствует заново проверенному плану.");
        return r;
    }
    private static byte[] ReadBounded(string path, int max)
    {
        using var stream = new FileStream(Preparation.SafePath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        CheckSingleLink(stream);
        if (stream.Length is <= 0 || stream.Length > max) throw new InvalidDataException("Размер журнала неверен.");
        byte[] data = new byte[stream.Length]; stream.ReadExactly(data); return data;
    }
    private static void DurableNew(string path, byte[] data)
    {
        using var stream = new FileStream(Preparation.SafePath(path), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        CheckSingleLink(stream);
        stream.Write(data);
        stream.Flush(true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenDirectory(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    private static DirectoryIdentity ReadIdentity(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("Требуется Windows.");
        path = Preparation.SafePath(path);
        RequireDirectory(path);
        // FILE_READ_ATTRIBUTES, share read/write/delete, OPEN_EXISTING, BACKUP_SEMANTICS | OPEN_REPARSE_POINT.
        using var handle = OpenDirectory(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)
            || (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0
            || (info.Attributes & (uint)FileAttributes.Directory) == 0)
            throw new IOException("Не удалось подтвердить идентичность папки транзакции.");
        return new(info.VolumeSerial, info.IndexHigh, info.IndexLow);
    }

    private static bool SameIdentity(string path, DirectoryIdentity expected)
    {
        try { return ReadIdentity(path) == expected; }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }


    private static void CheckSingleLink(FileStream file)
    {
        if (!OperatingSystem.IsWindows() || !GetFileInformationByHandle(file.SafeFileHandle, out var info)
            || info.Links != 1 || (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
            throw new IOException("Не удалось подтвердить обычный файл с одной жёсткой ссылкой.");
    }
    private static bool Expected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or
            NotSupportedException or JsonException or CryptographicException or FormatException;
}
