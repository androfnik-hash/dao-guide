using System.IO;

namespace DaoGuide;

public sealed partial class Preparation
{
    public IReadOnlyList<ComponentCheck> ComponentCatalog() =>
        DaoGuide.ComponentCatalog.Items.Select(c =>
        {
            try
            {
                return c.Id switch
                {
                    "laa" => AddressFlag() switch
                    {
                        "обнаружен" => new(c, ComponentStatus.Detected, "Установлен флаг LAA в заголовке PE32 x86."),
                        "не установлен" => new(c, ComponentStatus.Absent, "Флаг LAA в заголовке PE32 x86 отсутствует."),
                        _ => new(c, ComponentStatus.Unknown, "Формат PE32 x86 не подтверждён.")
                    },
                    "tale" => FindComponent(c, "PC_GAMER_TALE"),
                    "fix-ru" => FindComponent(c, "PatchFixRuDAO"),
                    "fix-multi" => FindComponent(c, "PatchFixMultiDAO"),
                    "ftg" => FindComponent(c, "FTG_UIMOD"),
                    "localisation-base" => FindIndicators(c, [
                        (Game, @"packages\core\audio\vo\ru-ru", "игра / русский звук"),
                        (Game, @"packages\core\data\ru-ru", "игра / русские данные")
                    ]),
                    "dlc" => new(c, ComponentStatus.Unknown, "Наличие утилит redist и отдельных модулей не подтверждает установку всех DLC; см. диагностику."),
                    _ => new(c, ComponentStatus.Unknown, "Надёжный локальный индикатор не установлен. Требуется ручная проверка.")
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException)
            {
                return new ComponentCheck(c, ComponentStatus.Unknown, "Не удалось безопасно прочитать индикаторы.");
            }
        }).ToArray();

    private ComponentCheck FindComponent(PackageComponent component, string name) =>
        FindIndicators(component, (from root in new[] { Game, Documents }
            from parent in new[] { "AddIns", @"packages\core\override" }
            select (root, Path.Combine(parent, name), (root == Game ? "игра" : "документы") + " / " + parent + " / " + name)).ToArray());

    private static ComponentCheck FindIndicators(PackageComponent component,
        IEnumerable<(string Root, string Relative, string Label)> candidates)
    {
        var detected = new List<string>();
        bool uncertain = false;
        foreach (var (root, relative, label) in candidates)
        {
            try
            {
                if (!File.GetAttributes(SafePath(root)).HasFlag(FileAttributes.Directory)) { uncertain = true; continue; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                uncertain = true;
                continue;
            }

            try
            {
                var attributes = File.GetAttributes(SafePath(Path.Combine(root, relative)));
                if (attributes.HasFlag(FileAttributes.Directory)) detected.Add(label);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                uncertain = true;
            }
        }
        if (detected.Count > 0) return new(component, ComponentStatus.Detected, "Найдены признаки: " + string.Join("; ", detected)
            + (uncertain ? ". Часть путей недоступна." : ".") + " Содержимое и версия не проверены.");
        return uncertain
            ? new(component, ComponentStatus.Unknown, "Часть путей не найдена или недоступна; отсутствие не подтверждено.")
            : new(component, ComponentStatus.Absent, "В проверяемых местах признаки не найдены; другие способы установки не исключены.");
    }
}
