using System.IO;
using System.Text.RegularExpressions;

namespace DaoGuide;

internal static class RouteRegistry
{
    private static bool Id(string? id) => id != null && Regex.IsMatch(id, @"^[a-z0-9][a-z0-9._-]{0,80}$");
    private static bool Text(string? text) => !string.IsNullOrWhiteSpace(text);
    private static InvalidDataException Bad(string message) => new("Некорректный справочник: " + message);

    internal static void Validate(Article[] articles, RouteStage[] stages)
    {
        if (articles.Length == 0) throw Bad("нет статей.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var checks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var article in articles)
        {
            if (article == null || !Id(article.Id) || !ids.Add(article.Id) || !Text(article.Title)
                || article.Group == null || article.Group == "favorites" || !Guide.Sections.ContainsKey(article.Group)
                || article.Blocks is not { Length: > 0 } || article.Sources is not { Length: > 0 })
                throw Bad("неполная статья, повтор ID или неизвестный раздел.");
            if (article.Blocks.Any(b => b == null || !Text(b.Title) || !Text(b.Text)))
                throw Bad("пустой блок статьи.");
            if (article.Sources.Any(s => s == null || !Text(s.Name) || (s.Url != null && !Guide.IsAllowed(s.Url))))
                throw Bad("непроверенный источник.");
            foreach (var item in article.Checklist ?? [])
                if (item == null || !Id(item.Id) || !Text(item.Text) || !checks.Add(item.Id))
                    throw Bad("неполная или повторная отметка.");
        }
        foreach (var article in articles)
            if ((article.Links ?? []).Any(link => !Id(link) || !ids.Contains(link)))
                throw Bad("ссылка на неизвестную статью.");

        var byId = articles.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var stageIds = new HashSet<string>(StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stage in stages)
        {
            if (stage == null || !Id(stage.Id) || !stageIds.Add(stage.Id) || !Text(stage.Title)
                || !Id(stage.PublicArticleId) || !byId.TryGetValue(stage.PublicArticleId, out var publicArticle)
                || !assigned.Add(stage.PublicArticleId) || publicArticle.Group != "route" || publicArticle.Stage != null)
                throw Bad("повтор этапа или некорректная открытая статья маршрута.");
            if (stage.SpoilerArticleId != null &&
                (!Id(stage.SpoilerArticleId) || !byId.TryGetValue(stage.SpoilerArticleId, out var gated)
                || !assigned.Add(stage.SpoilerArticleId) || gated.Group != "route" || gated.Stage != stage.Id))
                throw Bad("закрытая статья должна принадлежать только своему этапу.");
        }
        foreach (var article in articles)
        {
            if (article.Group == "route" && !assigned.Contains(article.Id))
                throw Bad("статья маршрута не включена в реестр.");
            if (article.Stage != null && (!stageIds.Contains(article.Stage) || article.Group != "route" || !assigned.Contains(article.Id)))
                throw Bad("неизвестный или неподтверждённый этап спойлеров.");
        }
    }

    internal static void ValidateProductionOrder(RouteStage[] stages)
    {
        if (stages.Length != 15 || stages.Where((stage, i) => stage == null || stage.Id != $"route-{i + 1:00}").Any())
            throw Bad("ожидается полный упорядоченный маршрут из 15 этапов.");
    }
}
