using System.IO;

namespace DaoGuide;

public static class SetupWizardPreferences
{
    // Installer selections are optional reminders, never execution instructions or verified state.
    public static IReadOnlyList<string> Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var file = File.OpenRead(Preparation.SafePath(path));
            if (file.Length > 8192) return [];
            using var reader = new StreamReader(file);
            var ids = reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            return SetupWizard.Steps.Skip(1).Where(s => s.Id != "final" && ids.Contains(s.Id)).Select(s => s.Id).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        { return []; }
    }
}