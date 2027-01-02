namespace DaoGuide;

public enum ComponentStatus { Unknown, Detected, Absent }

public sealed record PackageComponent(string Id, string Title, string Author, string Version,
    string SourceUrl, string Rights, string Note);

public sealed record ComponentCheck(PackageComponent Component, ComponentStatus Status, string Evidence);

public static class ComponentCatalog
{
    private const string Steam = "https://steamcommunity.com/sharedfiles/filedetails/?id=3306364602";
    private const string UnknownRights = "Право на распространение не установлено. Файлы не включены.";
    private const string UnknownVersion = "Не установлена";
    private const string Alternative = "Не совмещать исправления RU и Multi без отдельной проверки. Выбирать по языку и документации автора.";
    internal static readonly PackageComponent[] Items = [
        new("dlc", "Восстановление DLC Ultimate Edition", "BioWare / EA", UnknownVersion,
            "https://help.ea.com/en/articles/orders-and-rewards/dlc-for-classic-games/",
            UnknownRights, "Официальные утилиты redist и файлы вашей копии игры; доступность DLC проверяется в игре."),
        new("promo", "Бонусные / промо-предметы", "BioWare / EA", UnknownVersion,
            Steam, UnknownRights, "Состав и регистрация предметов требуют проверки; каталог не подтверждает права на DLC."),
        new("localisation-base", "Русские текст и озвучка основной игры", "BioWare / EA; состав стороннего пакета не проверен",
            UnknownVersion, Steam, UnknownRights, "Папки языка не доказывают полноту текста и озвучки."),
        new("localisation-dlc", "Русификация DLC", "Автор пакета не подтверждён", UnknownVersion,
            Steam, UnknownRights, "Точный состав перевода и совместимость с DLC требуют ручной проверки."),
        new("tale", "A Tale of Orzammar", "BioWare", UnknownVersion,
            Steam, UnknownRights, "Ищем известный идентификатор PC_GAMER_TALE, не проверяем содержимое."),
        new("laa", "LAA / 4GB", "NTCore", "Версия утилиты не установлена",
            "https://ntcore.com/software/4gb-patch/", UnknownRights,
            "Проверяется только флаг PE32 x86; способ его установки, подлинность EXE и совместимость неизвестны."),
        new("fix-ru", "Patch FixRuDAO", "Tomcraft991", "1.0.4b (источник)",
            "https://www.nexusmods.com/dragonage/mods/5061", UnknownRights, Alternative),
        new("fix-multi", "Patch FixMultiDAO", "Tomcraft991", "1.06b (источник)",
            "https://www.nexusmods.com/dragonage/mods/4959", UnknownRights, Alternative + " Проверен конкретный официальный RAR 1.06b; установка через отдельный мастер RAR/ERF."),
        new("ftg", "FtG UI (опционально)", "FollowTheGourd", "2.1 (источник)",
            "https://www.nexusmods.com/dragonage/mods/73", "Условия распространения конкретного архива требуют проверки. Файлы не включены.",
            "Ищем известное имя папки FTG_UIMOD; совместимость и версия установки не подтверждаются.")
    ];

    public static IReadOnlyList<ComponentCheck> Unchecked() =>
        Items.Select(c => new ComponentCheck(c, ComponentStatus.Unknown, "Выберите папки и проверьте установку.")).ToArray();
}
