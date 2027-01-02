using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Xml;

namespace DaoGuide;

public sealed partial class Preparation
{
    public const string Edition = "Dragon Age Ultimate Edition";
    public static readonly string[] Tools = [
        @"redist\DAOU_UpdateAddinsXML_Steam.exe", @"redist\DAUServiceSetup_Steam.exe", @"bin_ship\DAUpdater.exe"
    ];
    public string Game { get; }
    public string Documents { get; }
    public string Ini { get; }
    internal string PackageStore => store;
    internal bool IsGameRunning => running();
    internal static IReadOnlyList<string> BlockingProcessNames { get; } = Array.AsReadOnly(new[] { "DAOrigins", "DAOriginsConfig", "DAOriginsLauncher", "DAUpdater" });
    private static bool IsBlockingProcessRunning(string name)
    {
        var processes=Process.GetProcessesByName(name);
        try { return processes.Length>0; }
        finally { foreach(var proc in processes) proc.Dispose(); }
    }
    private readonly string store;
    private readonly Func<bool> running;
    private readonly string exe;

    public Preparation(string game, string documents, string store, Func<bool>? running = null)
        : this(game, documents, store, running, false) { }

    // Only the LAA journal recovery flow may open a validated game root with missing EXE.
    internal static Preparation ForLaaRecovery(string game, string documents, string store, Func<bool>? running = null)
        => new(game, documents, store, running, true);

    private Preparation(string game, string documents, string store, Func<bool>? running, bool laaRecovery)
    {
        Game = SafePath(game);
        Documents = SafePath(documents);
        this.store = SafePath(store);
        this.running = running ?? (() => BlockingProcessNames.Any(IsBlockingProcessRunning));
        if (!Path.GetFileName(Documents).Equals("Dragon Age", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(Path.GetDirectoryName(Documents)), "BioWare", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(@"Выберите папку BioWare\Dragon Age в документах.");
        exe = SafePath(Path.Combine(Game, @"bin_ship\DAOrigins.exe"));
        if (!Directory.Exists(SafePath(Path.Combine(Game, @"packages\core"))) ||
            !Directory.Exists(SafePath(Path.Combine(Game, "bin_ship"))))
            throw new InvalidDataException("Выберите корневую папку игры с bin_ship и packages.");
        Ini = SafePath(Path.Combine(Documents, @"Settings\DragonAge.ini"));
        if (File.Exists(exe)) _ = AddressFlag();
        else
        {
            if (!laaRecovery || !Directory.Exists(SafePath(Path.Combine(this.store, "laa-transactions"))))
                throw new InvalidDataException("DAOrigins.exe не найден. Обычная подготовка недоступна.");
            try
            {
                _ = File.GetAttributes(exe);
                throw new InvalidDataException("Восстановление LAA допустимо только при действительно отсутствующем EXE.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }

    internal static string SafePath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.Substring(2).Contains(':') ||
            path.Split('\\', '/').Any(part => part is "." or ".."))
            throw new InvalidDataException("Нужен локальный путь без переходов в другие папки.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (new DriveInfo(Path.GetPathRoot(full)!).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Выберите папку на локальном диске.");
        for (string? part = full; part != null; part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Ссылки и перенаправленные папки не поддерживаются.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
        return full;
    }

    internal static byte[] ReadSmall(string path)
    {
        using var file = File.OpenRead(SafePath(path));
        if (file.Length is <= 0 or > 2097152) throw new InvalidDataException("Неподдерживаемый размер файла.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    public static List<string> FindGames(string steam)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SafePath(steam) };
        string vdf = SafePath(Path.Combine(steam, @"steamapps\libraryfolders.vdf"));
        if (File.Exists(vdf))
        {
            string text = System.Text.Encoding.UTF8.GetString(ReadSmall(vdf));
            foreach (Match match in Regex.Matches(text, "\"path\"\\s*\"([^\"\\r\\n]+)\""))
                roots.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
        }
        var result = new List<string>();
        foreach (var root in roots)
        {
            try
            {
                string app = SafePath(Path.Combine(root, @"steamapps\appmanifest_47810.acf"));
                if (!File.Exists(app)) continue;
                string manifest = System.Text.Encoding.UTF8.GetString(ReadSmall(app));
                var folder = Regex.Match(manifest, "\"installdir\"\\s*\"([^\"\\\\/:]+)\"").Groups[1].Value;
                if (folder is "" or "." or "..") continue;
                string game = SafePath(Path.Combine(root, @"steamapps\common", folder));
                if (File.Exists(SafePath(Path.Combine(game, @"bin_ship\DAOrigins.exe")))) result.Add(game);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { }
        }
        return result;
    }

    private string AddressFlag()
    {
        using var file = File.OpenRead(SafePath(exe));
        using var pe = new PEReader(file);
        PEHeaders headers;
        try { headers = pe.PEHeaders; }
        catch (BadImageFormatException ex) { throw new InvalidDataException("Повреждён заголовок DAOrigins.exe.", ex); }
        if (headers.PEHeader == null || !headers.IsExe) throw new InvalidDataException("Неверный формат DAOrigins.exe.");
        if (headers.CoffHeader.Machine != Machine.I386 || headers.PEHeader.Magic != PEMagic.PE32)
            return "не подтверждён · ожидался PE32 x86";
        return headers.CoffHeader.Characteristics.HasFlag(Characteristics.LargeAddressAware)
            ? "обнаружен" : "не установлен";
    }

    public string ToolPath(string relative)
    {
        if (!Tools.Contains(relative)) throw new InvalidDataException("Неизвестная утилита.");
        return SafePath(Path.Combine(Game, relative));
    }

    public List<string> Diagnostics()
    {
        var lines = new List<string> { "LAA / 4GB · " + AddressFlag() };
        if (File.Exists(Ini)) lines.AddRange(Plan(null, null, null).Current);
        else lines.Add("DragonAge.ini · не найден. Запустите игру один раз для создания настроек.");
        foreach (var tool in Tools)
            lines.Add(tool + " · " + (File.Exists(ToolPath(tool)) ? "обнаружен файл, подлинность не подтверждена" : "не обнаружен"));
        foreach (var root in new[] { Game, Documents })
        {
            string directory = SafePath(Path.Combine(root, "AddIns"));
            string label = root == Game ? "Игра" : "Документы";
            if (!Directory.Exists(directory)) continue;
            var modules = Directory.EnumerateDirectories(directory).Select(Path.GetFileName)
                .Where(name => name != null && Regex.IsMatch(name, @"^[A-Za-z0-9_-]{1,80}$")).Take(41).ToArray();
            lines.Add($"{label} / AddIns · " + (modules.Length == 0 ? "папки модулей не найдены" :
                string.Join(", ", modules.Take(40)) + (modules.Length > 40 ? " …" : "")));
        }
        foreach (var name in new[] { "DAO_PRC_LEL", "PC_GAMER_TALE", "FTG_UIMOD", "PatchFixRuDAO", "PatchFixMultiDAO" })
        {
            var locations = new List<string>();
            foreach (var root in new[] { Game, Documents })
            {
                foreach (var parent in new[] { "AddIns", @"packages\core\override" })
                {
                    if (Directory.Exists(SafePath(Path.Combine(root, parent, name))))
                        locations.Add((root == Game ? "игра" : "документы") + " / " + parent);
                }
            }
            lines.Add(name + " · " + (locations.Count == 0 ? "не обнаружен" : "обнаружен: " + string.Join(", ", locations)));
            if (locations.Count > 1) lines.Add("Возможный конфликт: несколько копий " + name);
        }
        foreach (var relative in new[] { @"packages\core\audio\vo\ru-ru", @"packages\core\data\ru-ru" })
            lines.Add(relative + " · " + (Directory.Exists(SafePath(Path.Combine(Game, relative))) ? "обнаружена папка" : "не подтверждено"));
        lines.Add("Русский текст и звук · проверьте в игре. Настройки языка сами по себе не подтверждают наличие перевода.");
        string xml = SafePath(Path.Combine(Documents, @"Settings\AddIns.xml"));
        if (!File.Exists(xml)) lines.Add("AddIns.xml · не обнаружен");
        else
        {
            using var input = new MemoryStream(ReadSmall(xml));
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            int count = 0;
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.Name.Equals("AddInItem", StringComparison.OrdinalIgnoreCase)) count++;
            lines.Add($"AddIns.xml · записей {count}. Доступность проверьте в игре.");
        }
        return lines;
    }

    public IniPlan Plan(string? language, string? voice, bool? videos) =>
        IniSettings.Read(SafePath(Ini), language, voice, videos);
}
