using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DaoGuide;

public sealed record IniPlan(string Path, byte[] Before, byte[] After, List<string> Changes, List<string> Current);

internal static class IniSettings
{
    private static readonly Regex Key = new(@"^([ \t]*)(Locale|VOLanguage|DisableIntroMovies)([ \t]*=[ \t]*)([^ \t;#\r\n]+)([ \t]*(?:[;#].*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IniPlan Read(string path, string? language, string? voice, bool? videos)
    {
        if (language is not (null or "ru-ru" or "en-us") || voice is not (null or "ru-ru" or "en-us"))
            throw new InvalidDataException("Язык не поддерживается.");
        byte[] bytes = Preparation.ReadSmall(path);
        var encoding = bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble) ? Encoding.Unicode :
            bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble) ? Encoding.BigEndianUnicode :
            bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8 : Encoding.Latin1;
        string text = encoding.GetString(bytes);
        if (!encoding.GetBytes(text).SequenceEqual(bytes) || text.Any(c => c < ' ' && c is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException("Повреждённая или неподдерживаемая кодировка INI.");
        var changes = new List<string>();
        var current = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = Regex.Split(text, @"(\r\n|\n|\r)");
        bool section = false;
        for (int i = 0; i < lines.Length; i += 2)
        {
            string line = lines[i].Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line.EndsWith(']') && line.Length > 2)
            {
                section = true;
                continue;
            }
            if (!section || line.IndexOf('=') < 1)
                throw new InvalidDataException("Неверная структура DragonAge.ini.");
            var match = Key.Match(lines[i]);
            if (!match.Success)
            {
                if (Regex.IsMatch(line, @"^(Locale|VOLanguage|DisableIntroMovies)\s*=", RegexOptions.IgnoreCase))
                    throw new InvalidDataException("Не удалось разобрать параметр языка или заставок.");
                continue;
            }
            string name = match.Groups[2].Value;
            string old = match.Groups[4].Value;
            current.Add(name + " = " + old);
            if (!seen.Add(name)) throw new InvalidDataException("Повтор параметра " + name);
            string? value;
            if (name.Equals("DisableIntroMovies", StringComparison.OrdinalIgnoreCase))
            {
                if (old is not ("0" or "1")) throw new InvalidDataException("Неизвестный режим заставок.");
                value = videos == null ? null : videos.Value ? "1" : "0";
            }
            else
            {
                if (!Regex.IsMatch(old, @"^[a-zA-Z]{2}-[a-zA-Z]{2}$")) throw new InvalidDataException("Неверный код языка.");
                value = name.Equals("Locale", StringComparison.OrdinalIgnoreCase) ? language : voice;
            }
            if (value == null || value.Equals(old, StringComparison.OrdinalIgnoreCase)) continue;
            changes.Add($"{name}: {old} → {value}");
            lines[i] = match.Groups[1].Value + name + match.Groups[3].Value + value + match.Groups[5].Value;
        }
        if (!seen.Contains("Locale") || !seen.Contains("VOLanguage") || (videos != null && !seen.Contains("DisableIntroMovies")))
            throw new InvalidDataException("В INI отсутствуют нужные параметры. Сначала запустите игру и проверьте настройки.");
        return new(path, bytes, encoding.GetBytes(string.Concat(lines)), changes, current);
    }
}
