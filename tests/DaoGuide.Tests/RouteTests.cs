using DaoGuide;

static class RouteTests
{
    static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }

    public static void Run(Action<bool,string> check)
    {
        RouteStage[] stages = [
            new("route-01", "Этап один", "route-01-public", "route-01-spoilers"),
            new("route-02", "Этап два", "route-02-public", "route-02-spoilers")
        ];
        Article[] articles = [
            new("route-01-public", "Безопасный один", "route", [new("План","Подготовка")],
                [new("Источник", "https://www.primagames.com/")], Checklist: [new("route-01.step-1","Проверить снаряжение")],
                Links: ["route-01-spoilers","route-02-public","route-02-spoilers"]),
            new("route-01-spoilers", "СЕКРЕТ-ОДИН", "route", [new("Название тайны","КОМПРОМАТ-ОДИН")],
                [new("Гейт", "https://www.gamebanshee.com/")], "route-01", [new("route-01.hidden-1","СЕКРЕТНАЯ ОТМЕТКА")]),
            new("route-02-public", "Безопасный два", "route", [new("План","Проверка")], [new("Источник")]),
            new("route-02-spoilers", "СЕКРЕТ-ДВА", "route", [new("Название тайны","КОМПРОМАТ-ДВА")],
                [new("Гейт")], "route-02", [new("route-02.hidden-1","ВТОРАЯ ТАЙНА")])
        ];
        var route = new Guide(articles, stages);
        check(route.RouteStages.Select(s => s.Id).SequenceEqual(["route-01","route-02"]), "Route registry order");
        check(route.Search("").Count == 2 && route.Search("секрет", true).Count == 0 &&
            route.Search("компромат", true).Count == 0 && !route.Open("route-01-spoilers", true), "Route default gates every search and direct open");
        var favorites = new HashSet<string> { "route-01-spoilers", "route-02-public" };
        check(route.Favorites(favorites).Select(a => a.Id).SequenceEqual(["route-02-public"]), "Favorites do not reveal hidden spoiler title");
        check(route.Open("route-01-public") && route.LinksFor(route.Current!).Select(a => a.Id).SequenceEqual(["route-02-public"]), "Default links do not reveal spoilers");
        var checks = new HashSet<string> { "route-01.step-1", "route-01.hidden-1" };
        check(route.RouteProgress("route-01", checks) == new RouteCompletion(1,1), "Route counts exclude hidden checklist");
        route.Stage = "route-01";
        check(route.Stage == null && !route.Open("route-01-spoilers"), "Stage alone cannot enable spoilers");
        route.AllowSpoilers = true;
        check(route.Current == null && !route.Back() && route.Search("секрет").Count == 0, "Global toggle alone resets view and reveals nothing");
        route.Stage = "unknown";
        check(route.Stage == null && route.Search("секрет",true).Count == 0, "Unknown stage fails closed");
        route.Stage = "route-01";
        check(route.Search("секрет").Select(a=>a.Id).SequenceEqual(["route-01-spoilers"])
            && route.Search("КОМПРОМАТ-ДВА", true).Count == 0 && !route.Open("route-02-spoilers", true), "Only exact selected stage visible");
        check(route.Favorites(favorites).Any(a => a.Id == "route-01-spoilers"), "Favorite returns only after correct opt-in");
        check(route.Open("route-01-public") && route.LinksFor(route.Current!).Select(a => a.Id)
            .SequenceEqual(["route-01-spoilers","route-02-public"]), "Links respect selected scope");
        check(route.Open("route-01-spoilers"), "Opening selected spoiler detail works");
        route.Stage = "route-02";
        check(route.Current == null && !route.Back() && route.Search("СЕКРЕТ-ОДИН").Count == 0
            && route.Search("СЕКРЕТ-ДВА").Count == 1, "Stage switch flushes stale view and history");
        route.AllowSpoilers = false;
        check(route.Stage == null && route.Current == null && !route.Back() && route.Search("секрет",true).Count == 0
            && checks.Contains("route-01.hidden-1") && favorites.Contains("route-01-spoilers"), "Disable clears scope not progress");
        route.AllowSpoilers = true;
        check(route.Search("секрет").Count == 0, "Re-enable requires separate stage selection");
        route.Hidden.Add("route");
        route.Stage = "route-01";
        check(route.Search("").Count == 0 && route.Search("секрет",true).Select(a=>a.Id).SequenceEqual(["route-01-spoilers"])
            && route.RouteProgress("route-01", checks) == null, "Section hiding is independent, route counts not exposed");
        route.AllowSpoilers = false;
        check(route.Search("секрет",true).Count == 0 && !route.Open("route-01-spoilers",true), "Hidden section search never bypasses spoiler gate");
        route.Hidden.Clear();
        check(route.Open("route-01-public") && route.Open("route-02-public"), "Route navigation opens public stages");
        route.Hidden.Add("route");
        check(!route.Back() || route.Current == null, "History won't resurrect hidden section");
        check(Rejected(() => new Guide(articles, [stages[0], stages[0]])), "Duplicate registry stage refused");
        check(Rejected(() => new Guide(articles, [stages[0] with { SpoilerArticleId = "route-02-spoilers" }, stages[1]])), "Cross-stage mapping refused");
        check(Rejected(() => new Guide(articles, [stages[0] with { PublicArticleId = "route-01-spoilers" }, stages[1]])), "Gated article cannot be public route heading");
        check(Rejected(() => new Guide([.. articles, articles[0]], stages)), "Duplicate article ID refused");
        var duplicate = articles[1] with { Checklist = [new("route-01.step-1","duplicate")] };
        check(Rejected(() => new Guide([articles[0], duplicate, articles[2], articles[3]], stages)), "Duplicate checklist across gate refused");
        check(Rejected(() => new Guide([articles[0] with { Links = ["missing-id"] }, .. articles.Skip(1)], stages)), "Dangling link refused");
        check(Rejected(() => new Guide([articles[0] with { Sources = [new("bad","https://www.primagames.com.evil.example/")] }, .. articles.Skip(1)], stages)), "Untrusted source refused at content validation");
        check(Guide.IsAllowed("https://www.primagames.com/") && Guide.IsAllowed("https://primagames.com/")
            && Guide.IsAllowed("https://www.gamebanshee.com/") && Guide.IsAllowed("https://gamebanshee.com/")
            && !Guide.IsAllowed("https://www.primagames.com:444/") && !Guide.IsAllowed("https://foo@www.gamebanshee.com/") && !Guide.IsAllowed("https://@www.gamebanshee.com/")
            && !Guide.IsAllowed("https://www.gamebanshee.com.evil.example/") && !Guide.IsAllowed("http://www.primagames.com/"),
            "Trusted route source host, HTTPS and standard port restrictions");
    }
    public static void Integrated(Action<bool,string> check)
    {
        var route = Guide.Load();
        var stages = route.RouteStages;
        check(stages.Count == 15 && stages.Select(s => s.Id).SequenceEqual(Enumerable.Range(1,15).Select(i=>$"route-{i:00}")),
            "Integrated route contains exactly 15 ordered stages");
        var publicArticles = route.Search("").Where(a=>a.Group=="route").ToArray();
        check(publicArticles.Length == 15 && publicArticles.All(a=>a.Stage==null), "Integrated default exposes exactly 15 public cards");
        var all = new Dictionary<string,Article>(StringComparer.Ordinal);
        foreach (var article in publicArticles) all.Add(article.Id, article);
        foreach (var stage in stages)
        {
            var publicEntry = publicArticles.Single(a=>a.Id==stage.PublicArticleId);
            check(stage.SpoilerArticleId != null && !route.Open(stage.SpoilerArticleId, true)
                && route.LinksFor(publicEntry).All(a=>a.Stage==null)
                && route.Favorites(new HashSet<string>{stage.SpoilerArticleId}).Count==0,
                $"Integrated gate default {stage.Id}");
            route.AllowSpoilers = true;
            check(route.Search("").Count(a=>a.Group=="route")==15, $"Integrated global only {stage.Id}");
            route.Stage = stage.Id;
            var visible = route.Search("").Where(a=>a.Group=="route").ToArray();
            var detail = visible.Single(a=>a.Stage==stage.Id);
            check(visible.Length==16 && detail.Id==stage.SpoilerArticleId && route.Open(detail.Id)
                && route.LinksFor(publicEntry).Any(a=>a.Id==detail.Id)
                && route.Favorites(new HashSet<string>{detail.Id}).Single().Id==detail.Id,
                $"Integrated exact gate {stage.Id}");
            all.Add(detail.Id, detail);
            var completed = (detail.Checklist??[]).Select(i=>i.Id).ToHashSet(StringComparer.Ordinal);
            check(route.RouteProgress(stage.Id, completed)==new RouteCompletion(0, publicEntry.Checklist?.Length??0),
                $"Integrated public-only counts {stage.Id}");
            route.AllowSpoilers=false;
            check(route.Current==null && !route.Back() && route.Stage==null && !route.Open(detail.Id,true),
                $"Integrated disable resets navigation {stage.Id}");
        }
        check(all.Count==30 && all.Values.All(a=>a.Blocks.Length>0 && a.Sources.Length>0 &&
            a.Sources.All(s=>s.Url==null || Guide.IsAllowed(s.Url))), "Integrated all 30 cards loaded with trusted sources");
        var checkIds=all.Values.SelectMany(a=>a.Checklist??[]).Select(i=>i.Id).ToArray();
        check(checkIds.Distinct(StringComparer.Ordinal).Count()==checkIds.Length, "Integrated globally unique route checklist IDs");
        Console.WriteLine($"ROUTE INVENTORY: {all.Count} cards / {all.Values.Sum(a=>a.Blocks.Length)} blocks / {checkIds.Length} checklist items");
    }

}
