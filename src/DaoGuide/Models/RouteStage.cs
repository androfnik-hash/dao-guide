namespace DaoGuide;

// Public, spoiler-safe stage index. The gated article ID is a reference, never a public heading.
public sealed record RouteStage(string Id, string Title, string PublicArticleId, string? SpoilerArticleId = null);
public sealed record RouteDocument(RouteStage[] Stages, Article[] Articles);
public sealed record RouteCompletion(int Checked, int Total);
