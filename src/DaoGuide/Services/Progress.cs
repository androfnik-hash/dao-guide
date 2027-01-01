using System.IO;
using System.Text.Json;

namespace DaoGuide;

public sealed class Progress
{
    [System.Text.Json.Serialization.JsonInclude]
    public int Version { get; private set; } = 2;
    public HashSet<string> Hidden { get; init; } = [];
    public HashSet<string> Favorites { get; init; } = [];
    public HashSet<string> Checked { get; init; } = [];

    public static Progress Load(string path)
    {
        if (!File.Exists(path)) return new();
        var data = JsonSerializer.Deserialize<Progress>(File.ReadAllText(path));
        if (data is not { Version: 1 or 2, Favorites: not null, Checked: not null, Hidden: not null })
            throw new JsonException("Неизвестный формат отметок.");
        data.Version = 2;
        return data;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, path, true);
    }
}
