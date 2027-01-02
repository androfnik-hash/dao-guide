using System.IO;
using System.Text.Json;

namespace DaoGuide;

public sealed class Guide(Article[] articles)
{
    private readonly Stack<Article?> history = new();
    public Article? Current { get; private set; }
    private bool allowed;
    private string? stage;
    public HashSet<string> Hidden { get; set; } = [];
    public static readonly Dictionary<string, string> Sections = new()
    {
        ["setup"] = "Подготовка игры", ["basics"] = "Основы", ["tactics"] = "Тактики",
        ["favorites"] = "Избранное"
    };

    public bool AllowSpoilers
    {
        get => allowed;
        set { allowed = value; Reset(); }
    }

    public string? Stage
    {
        get => stage;
        set { stage = value; Reset(); }
    }

    public static Guide Load()
    {
        using var stream = typeof(Guide).Assembly.GetManifestResourceStream("DaoGuide.Content.ru.json")
            ?? throw new InvalidDataException("Нет материалов справочника.");
        return new Guide(JsonSerializer.Deserialize<Article[]>(stream) ?? throw new InvalidDataException());
    }

    private IEnumerable<Article> Visible => articles.Where(a => a.Stage == null ||
        (allowed && !string.IsNullOrWhiteSpace(stage) && a.Stage == stage));

    public List<Article> Search(string query, bool includeHidden = false)
    {
        string term = query.Trim();
        bool Match(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
        return Visible.Where(a => (includeHidden || !Hidden.Contains(a.Group)) &&
            (Match(a.Title) || Match(Sections[a.Group]) ||
            a.Blocks.Any(b => Match(b.Title) || Match(b.Text)) ||
            (a.Checklist ?? []).Any(i => Match(i.Text)))).ToList();
    }

    public bool Open(string id, bool includeHidden = false)
    {
        var next = Visible.FirstOrDefault(a => a.Id == id && (includeHidden || !Hidden.Contains(a.Group)));
        if (next == null) return false;
        if (Current != next) history.Push(Current);
        Current = next;
        return true;
    }

    public bool Back()
    {
        if (!history.TryPop(out var previous)) return false;
        Current = previous;
        return true;
    }

    public void Reset()
    {
        history.Clear();
        Current = null;
    }

    public static bool IsAllowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "steamcommunity.com" or "store.steampowered.com" or "www.nexusmods.com"
            or "eaassets-a.akamaihd.net" or "ntcore.com" or "forums.ea.com" or "help.ea.com";
}
