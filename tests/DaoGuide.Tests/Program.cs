using DaoGuide;

static void Check(bool success, string name)
{
    if (!success) throw new Exception(name);
    Console.WriteLine("OK " + name);
}

var fixture = new Guide([
    new("start", "Проверка", "setup", [], []),
    new("secret", "Тайна", "basics", [new("Подробности", "Скрытый текст")], [], "stage")
]);
Check(fixture.Search("секрет").Count == 0 && fixture.Search("СКРЫТЫЙ").Count == 0
    && !fixture.Open("secret"), "Hidden title, body and direct link");
fixture.AllowSpoilers = true;
Check(!fixture.Open("secret"), "Stage required");
fixture.Stage = "stage";
Check(fixture.Open("secret") && fixture.Search("тайна").Count == 1, "Explicit opt-in");
fixture.AllowSpoilers = false;
Check(fixture.Current == null && !fixture.Back() && fixture.Search("").Count == 1, "Reset on hiding");
var guide = Guide.Load();
var articles = guide.Search("");
Check(articles.Count >= 8 && articles.All(a => a.Stage == null), "Public content only");
Check(articles.Select(a => a.Id).Distinct().Count() == articles.Count, "Unique article IDs");
Check(articles.SelectMany(a => a.Checklist ?? []).Select(c => c.Id).Distinct().Count()
    == articles.Sum(a => a.Checklist?.Length ?? 0), "Unique checklist IDs");
Check(articles.All(a => a.Blocks.Length > 0 && a.Sources.Length > 0) &&
    articles.Where(a => a.Group != "route").All(a =>
    (a.Links ?? []).All(id => articles.Any(b => b.Id == id))), "Sources and cross references");
Check(guide.Search("  ТАКТИКИ ").Any(a => a.Id == "tactics"), "Cyrillic search");
Check(articles.SelectMany(a => a.Blocks).All(b => !b.Text.Contains(@"\n")), "No escaped line breaks");
Check(guide.Open("setup") && guide.Current?.Id == "setup" && guide.Back() && guide.Current == null, "Home setup back");
Check(guide.Search("").SelectMany(a => a.Sources).Where(s => s.Url != null)
    .All(s => Guide.IsAllowed(s.Url!)), "Trusted links");
Check(!Guide.IsAllowed("https://www.nexusmods.com.invalid/") && !Guide.IsAllowed("file:///data"), "Reject external schemes and fake hosts");
var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "progress.json");
var progress = new Progress();
progress.Favorites.Add("setup");
progress.Checked.Add("setup.dlc");
progress.Save(path);
progress = Progress.Load(path);
Check(progress.Favorites.Contains("setup") && progress.Checked.Contains("setup.dlc"), "Persistent IDs");
File.WriteAllText(path, """{"Version":1,"Favorites":["tactics"],"Checked":["setup.start"]}""");
var migrated = Progress.Load(path);
migrated.Hidden.Add("tactics");
migrated.Save(path);
migrated = Progress.Load(path);
Check(migrated.Version == 2 && migrated.Favorites.Contains("tactics") && migrated.Checked.Contains("setup.start")
    && migrated.Hidden.Contains("tactics"), "V1 migration");
guide.Hidden = migrated.Hidden;
Check(!guide.Open("tactics") && guide.Search("тактики").All(a => a.Group != "tactics")
    && guide.Search("тактики", true).Any(a => a.Id == "tactics"), "Hidden opt-in search");
Check(!fixture.Open("secret", true) && fixture.Search("тайна", true).Count == 0, "Spoiler boundary");
migrated.Hidden.Clear();
Check(guide.Open("tactics"), "Restore section");
PreparationTests.Run(Check);
ArchivePreviewTests.Run(Check);
PackageTransactionTests.Run(Check);
MultiProfileTests.Run(Check);
RuntimeTermsTests.Run(Check);
RouteTests.Run(Check);
RouteTests.Integrated(Check);
SetupWizardTests.Run(Check);
DazipCacheTests.Run(Check);
BaseRuTests.Run(Check);
LaaPatchTests.Run(Check);
File.WriteAllText(path, "{");
try
{
    Progress.Load(path);
    throw new Exception("Invalid progress accepted");
}
catch (System.Text.Json.JsonException)
{
    Check(File.ReadAllText(path) == "{", "Corrupt file preserved");
}
