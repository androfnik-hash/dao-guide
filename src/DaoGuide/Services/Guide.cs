using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DaoGuide;

public sealed class Guide
{
    private readonly Article[] articles;
    private readonly RouteStage[] routeStages;
    private readonly Stack<Article?> history = new();
    private Article? current;
    private bool currentIncludeHidden;
    private bool allowed;
    private string? stage;
    public HashSet<string> Hidden { get; set; } = [];

    public Guide(Article[] articles, RouteStage[]? stages = null)
    {
        if (stages != null) RouteRegistry.Validate(articles, stages);
        this.articles = articles.ToArray();
        routeStages = stages?.ToArray() ?? [];
    }

    public Article? Current => current != null && CanSee(current, currentIncludeHidden) ? current : null;
    public IReadOnlyList<RouteStage> RouteStages => Array.AsReadOnly(routeStages);
    public static readonly Dictionary<string, string> Sections = new()
    {
        ["setup"] = "Подготовка игры", ["basics"] = "Основы", ["tactics"] = "Тактики",
        ["route"] = "Маршрут Origins", ["favorites"] = "Избранное"
    };

    // Session only: turning global permission off clears the exact stage and all navigation history.
    public bool AllowSpoilers
    {
        get => allowed;
        set { allowed = value; if (!allowed) stage = null; Reset(); }
    }

    public string? Stage
    {
        get => stage;
        set
        {
            stage = allowed && !string.IsNullOrWhiteSpace(value)
                && (routeStages.Length != 0 ? routeStages.Any(s => s.Id == value) : articles.Any(a => a.Stage == value))
                ? value : null;
            Reset();
        }
    }

    public static Guide Load()
    {
        using var stream = typeof(Guide).Assembly.GetManifestResourceStream("DaoGuide.Content.ru.json")
            ?? throw new InvalidDataException("Нет материалов справочника.");
        var baseArticles = JsonSerializer.Deserialize<Article[]>(stream) ?? throw new InvalidDataException("Нет статей.");
        using var route = typeof(Guide).Assembly.GetManifestResourceStream("DaoGuide.Content.route.ru.json")
            ?? throw new InvalidDataException("Нет материалов маршрута.");
        var document = JsonSerializer.Deserialize<RouteDocument>(route,
            new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
            ?? throw new InvalidDataException("Нет маршрута.");
        if (document.Stages == null || document.Articles == null)
            throw new InvalidDataException("Нет этапов или статей маршрута.");
        RouteRegistry.ValidateProductionOrder(document.Stages);
        return new Guide([.. baseArticles, .. document.Articles], document.Stages);
    }

    private bool GateAllows(Article article) =>
        article.Stage == null || (allowed && stage != null && article.Stage == stage);

    private bool CanSee(Article article, bool includeHidden = false) =>
        GateAllows(article) && (includeHidden || !Hidden.Contains(article.Group));

    public List<Article> Search(string query, bool includeHidden = false)
    {
        string term = query.Trim();
        bool Match(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
        return articles.Where(a => CanSee(a, includeHidden) &&
            (Match(a.Title) || Match(Sections[a.Group]) ||
            a.Blocks.Any(b => Match(b.Title) || Match(b.Text)) ||
            (a.Checklist ?? []).Any(i => Match(i.Text)))).ToList();
    }

    public List<Article> Favorites(ISet<string> ids) =>
        articles.Where(a => CanSee(a) && ids.Contains(a.Id)).ToList();

    public List<Article> LinksFor(Article source)
    {
        var visibleSource = articles.FirstOrDefault(a => a.Id == source.Id && GateAllows(a));
        if (visibleSource == null) return [];
        return (visibleSource.Links ?? [])
            .Select(id => articles.FirstOrDefault(a => a.Id == id && CanSee(a)))
            .OfType<Article>().ToList();
    }

    public RouteStage? StageForArticle(string id)
    {
        if (!articles.Any(a => a.Id == id && GateAllows(a))) return null;
        return routeStages.FirstOrDefault(s => s.PublicArticleId == id || s.SpoilerArticleId == id);
    }

    // Public checklist counts only. No count derived from a gated chapter or hidden section.
    public RouteCompletion? RouteProgress(string stageId, ISet<string> completed)
    {
        var entry = routeStages.FirstOrDefault(s => s.Id == stageId);
        var article = entry == null ? null : articles.FirstOrDefault(a => a.Id == entry.PublicArticleId && CanSee(a));
        if (article == null) return null;
        var list = article.Checklist ?? [];
        return new(list.Count(i => completed.Contains(i.Id)), list.Length);
    }

    public bool Open(string id, bool includeHidden = false)
    {
        var next = articles.FirstOrDefault(a => a.Id == id && CanSee(a, includeHidden));
        if (next == null) return false;
        if (Current != next) history.Push(Current);
        current = next;
        currentIncludeHidden = includeHidden;
        return true;
    }

    public bool Back()
    {
        while (history.TryPop(out var previous))
        {
            if (previous != null && !CanSee(previous)) continue;
            current = previous;
            currentIncludeHidden = false;
            return true;
        }
        current = null;
        currentIncludeHidden = false;
        return false;
    }

    public void Reset()
    {
        history.Clear();
        current = null;
        currentIncludeHidden = false;
    }

    public static bool IsAllowed(string url) =>
        !string.IsNullOrEmpty(url) && url == url.Trim() && !url.Contains('@') && !url.Any(c => char.IsControl(c) || c == '\\') &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "steamcommunity.com" or "store.steampowered.com" or "www.nexusmods.com"
            or "eaassets-a.akamaihd.net" or "ntcore.com" or "forums.ea.com" or "help.ea.com"
            or "primagames.com" or "www.primagames.com" or "gamebanshee.com" or "www.gamebanshee.com";
}
