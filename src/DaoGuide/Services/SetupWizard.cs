using System.IO;
using System.Text.Json;

namespace DaoGuide;

public enum WizardCompletion { Pending, Manual, Skipped }
public sealed record WizardStep(string Id, string Title);

public sealed class SetupWizard
{
    public static IReadOnlyList<WizardStep> Steps { get; } = Array.AsReadOnly(new WizardStep[]
    {
        new("paths", "Папки игры и документов"),
        new("dlc", "Восстановление купленных DLC"),
        new("bonus", "Бонусные дополнения DAZIP"),
        new("base-ru", "Русский язык основной игры"),
        new("dlc-ru", "Русский перевод DLC"),
        new("tale", "A Tale of Orzammar"),
        new("fixes", "Исправления и интерфейс"),
        new("final", "Язык, заставки и итоговая проверка")
    });
    // Keep the v1 IDs and marks stable even though the wizard now presents five pages.
    public static IReadOnlyList<string> PageTitles { get; } = Array.AsReadOnly(new[] { "Папки", "DLC", "Русский язык", "Дополнительно", "Готово" });
    private static readonly int[][] PageSteps = [[0], [1, 2, 5], [3, 4], [6], [7]];
    public int PageIndex => Array.FindIndex(PageSteps, group => group.Contains(Index));
    public void BackPage() => state = state with { Index = PageSteps[Math.Max(0, PageIndex - 1)][0] };
    public void AdvancePage(WizardCompletion completion)
    {
        if (!validPaths || PageIndex == 0 || completion is not (WizardCompletion.Manual or WizardCompletion.Skipped))
            throw new InvalidDataException("Сначала проверьте и сохраните папки.");
        int page = PageIndex;
        foreach (int i in PageSteps[page])
            if (CompletionAt(i) == WizardCompletion.Pending) state.Completed[Steps[i].Id] = completion;
        state = state with { Index = PageSteps[Math.Min(page + 1, PageSteps.Length - 1)][0] };
    }
    private sealed record State(int Version, int Index, string Game, string Documents,
        Dictionary<string, WizardCompletion> Completed, string? PackageRoot = null);
    private State state = new(1, 0, "", "", []);
    private bool validPaths;
    public bool Recovered { get; private set; }
    public int Index => state.Index;
    public string Game => state.Game;
    public string Documents => state.Documents;
    public string PackageRoot
    {
        get
        {
            try { if (state.PackageRoot is not { Length: > 0 and <= 4096 } root) return ""; string safe = Preparation.SafePath(root); return Directory.Exists(safe) ? safe : ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { return ""; }
        }
    }
    public void SetPackageRoot(string input)
    {
        string root = Preparation.SafePath(input);
        if (root.Length > 4096 || !Directory.Exists(root)) throw new InvalidDataException("Папка пакетов не найдена.");
        state = state with { PackageRoot = root };
    }
    public WizardCompletion CompletionAt(int index) => state.Completed.GetValueOrDefault(Steps[index].Id);
    public bool Finished => Index == Steps.Count - 1 && CompletionAt(Index) != WizardCompletion.Pending;

    public static SetupWizard Load(string path)
    {
        var result = new SetupWizard();
        if (!File.Exists(path)) return result;
        try
        {
            using var file = File.OpenRead(Preparation.SafePath(path));
            if (file.Length is <= 0 or > 65536) throw new JsonException("Размер состояния.");
            var value = JsonSerializer.Deserialize<State>(file);
            if (value is not { Version: 1, Index: >= 0 and < 8, Game: not null, Documents: not null, Completed: not null }
                || value.Game.Length > 4096 || value.Documents.Length > 4096
                || value.Completed.Any(p => !Steps.Any(s => s.Id == p.Key) || !Enum.IsDefined(p.Value))
                || (value.Index > 0 && value.Completed.GetValueOrDefault("paths") != WizardCompletion.Manual))
                throw new JsonException("Неизвестный формат мастера.");
            result.state = value.PackageRoot?.Length > 4096 ? value with { PackageRoot = null } : value;
        }
        catch (JsonException) { result.Recovered = true; }
        return result;
    }

    public void AcceptPaths(Preparation prep)
    {
        if (!Directory.Exists(prep.Documents))
            throw new InvalidDataException("Папка документов пока не создана. Запустите игру самостоятельно один раз и закройте её.");
        if (Under(prep.Game, prep.Documents) || Under(prep.Documents, prep.Game))
            throw new InvalidDataException("Папки игры и документов должны быть раздельными.");
        bool same = string.Equals(Game, prep.Game, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Documents, prep.Documents, StringComparison.OrdinalIgnoreCase);
        state = new(1, 1, prep.Game, prep.Documents, same ? state.Completed : [], state.PackageRoot);
        state.Completed["paths"] = WizardCompletion.Manual;
        validPaths = true;
    }

    private static bool Under(string path, string parent) =>
        string.Equals(path, parent, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public Preparation? ValidateResume(string store)
    {
        validPaths = false;
        if (Game.Length == 0 || Documents.Length == 0) return null;
        try
        {
            var prep = new Preparation(Game, Documents, store);
            if (!Directory.Exists(prep.Documents) || Under(prep.Game, prep.Documents) || Under(prep.Documents, prep.Game))
                throw new InvalidDataException("Папки больше не подтверждены.");
            validPaths = CompletionAt(0) == WizardCompletion.Manual;
            return validPaths ? prep : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            state = state with { Index = 0, Completed = [] };
            return null;
        }
    }

    public void OpenPaths() => state = state with { Index = 0 };
    public void Back() => state = state with { Index = Math.Max(0, Index - 1) };
    public void Advance(WizardCompletion completion)
    {
        if (!validPaths || Index == 0 || completion is not (WizardCompletion.Manual or WizardCompletion.Skipped))
            throw new InvalidDataException("Сначала проверьте и сохраните папки.");
        state.Completed[Steps[Index].Id] = completion;
        state = state with { Index = Math.Min(Index + 1, Steps.Count - 1) };
    }
    public void Retry() => state.Completed.Remove(Steps[Index].Id);

    public void Save(string path)
    {
        path = Preparation.SafePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, state);
            file.Flush(true);
        }
        if (Recovered && File.Exists(path))
        {
            // Atomic replace retains the original corrupt file under a unique recovery name.
            File.Replace(temporary, path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
        }
        else File.Move(temporary, path, true);
        Recovered = false;
    }
}