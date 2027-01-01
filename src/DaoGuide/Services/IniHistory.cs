using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DaoGuide;

public sealed record Backup(string Id, string Path, string Before, string After, string[] Changes);

public sealed partial class Preparation
{
    private string History => SafePath(Path.Combine(store, "preparation"));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private string RecordPath(string id, string extension)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Неверный номер копии.");
        return SafePath(Path.Combine(History, id + extension));
    }

    private void CheckReady()
    {
        if (running()) throw new IOException("Закройте игру и её настройки.");
        if ((File.GetAttributes(SafePath(Ini)) & FileAttributes.ReadOnly) != 0)
            throw new IOException("Файл доступен только для чтения.");
    }

    private void Log(string message) =>
        File.AppendAllText(SafePath(Path.Combine(History, "journal.log")), $"{DateTimeOffset.Now:O} {message}\r\n");

    private static void Create(string file, byte[] bytes)
    {
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(true);
    }

    public Backup? Latest()
    {
        if (!Directory.Exists(History)) return null;
        foreach (var file in Directory.EnumerateFiles(History, "*.json").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            var record = JsonSerializer.Deserialize<Backup>(ReadSmall(file)) ?? throw new InvalidDataException("Повреждён журнал.");
            if (!string.Equals(record.Path, Ini, StringComparison.OrdinalIgnoreCase)) continue;
            if (Path.GetFileName(file) != record.Id + ".json" || record.Changes == null)
                throw new InvalidDataException("Повреждён журнал.");
            if (File.Exists(RecordPath(record.Id, ".restored"))) continue;
            if (Hash(ReadSmall(Ini)) == record.Before) continue;
            return record;
        }
        return null;
    }

    public void Apply(IniPlan plan)
    {
        if (plan.Path != Ini || plan.Changes.Count == 0) throw new InvalidDataException("Нет изменений для применения.");
        CheckReady();
        if (!ReadSmall(Ini).SequenceEqual(plan.Before)) throw new IOException("INI изменился. Постройте план заново.");
        Directory.CreateDirectory(History);
        using var guard = new FileStream(SafePath(Path.Combine(History, "write.lock")), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var record = new Backup(Guid.NewGuid().ToString("N"), Ini, Hash(plan.Before), Hash(plan.After), plan.Changes.ToArray());
        var backup = RecordPath(record.Id, ".bak");
        Create(backup, plan.Before);
        if (Hash(ReadSmall(backup)) != record.Before) throw new IOException("Проверка резервной копии не пройдена.");
        Create(RecordPath(record.Id, ".json"), JsonSerializer.SerializeToUtf8Bytes(record));
        Log($"План {record.Id} {record.Before} → {record.After} {string.Join(", ", record.Changes)}");
        Replace(plan.Before, plan.After);
        Log("Проверено " + record.Id);
    }

    public void Rollback(Backup record)
    {
        CheckReady();
        using var guard = new FileStream(SafePath(Path.Combine(History, "write.lock")), FileMode.Open, FileAccess.Write, FileShare.None);
        var current = Latest();
        if (current == null || current.Id != record.Id || current.Before != record.Before || current.After != record.After)
            throw new IOException("Выбранная копия устарела.");
        var backup = ReadSmall(RecordPath(record.Id, ".bak"));
        var existing = ReadSmall(Ini);
        if (Hash(backup) != record.Before || Hash(existing) != record.After)
            throw new IOException("Файл или копия изменились. Откат остановлен.");
        Log("Запрошен откат " + record.Id);
        Replace(existing, backup);
        Create(RecordPath(record.Id, ".restored"), []);
        Log("Откат проверен " + record.Id);
    }

    private void Replace(byte[] expected, byte[] replacement)
    {
        var temp = SafePath(Ini + "." + Guid.NewGuid().ToString("N") + ".tmp");
        Create(temp, replacement);
        try
        {
            CheckReady();
            if (!ReadSmall(Ini).SequenceEqual(expected)) throw new IOException("Файл изменился после проверки.");
            File.Replace(temp, Ini, null);
            if (!ReadSmall(Ini).SequenceEqual(replacement))
                throw new IOException("Проверка результата не пройдена. Сохранена резервная копия.");
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
