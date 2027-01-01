namespace DaoGuide;

public record Block(string Title, string Text);
public record Source(string Name, string? Url = null);
public record Item(string Id, string Text);
public record Article(string Id, string Title, string Group, Block[] Blocks, Source[] Sources,
    string? Stage = null, Item[]? Checklist = null, string[]? Links = null);
