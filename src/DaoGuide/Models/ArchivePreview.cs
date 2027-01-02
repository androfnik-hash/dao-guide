namespace DaoGuide;

public enum ArchiveEntryStatus { Unverified, New, Identical, Conflict, Blocked }

public sealed record ArchiveEntryPreview(string Name, long Bytes, string Sha256, string? Target, ArchiveEntryStatus Status);
public sealed record ArchivePreview(string ComponentId, string ArchiveSha256,
    IReadOnlyList<ArchiveEntryPreview> Entries, bool VerifiedProfile);

// Only built-in reviewed data may supply this profile. No archive or UI may provide it.
internal sealed record VerifiedArchiveProfile(string ComponentId, string Sha256, IReadOnlyDictionary<string,string> Targets);
