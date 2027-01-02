# Источники и права

| Материал | Автор / источник | Применение |
|---|---|---|
| [Галерея Ultimate Edition](https://store.steampowered.com/app/47810/Dragon_Age_Origins__Ultimate_Edition/) | BioWare / Electronic Arts, Steam | Ссылка на страницу. Право на распространение отдельных кадров не установлено. |
| [Политика EA](https://help.ea.com/en/articles/security-and-rules/ea-content-policy/) | Electronic Arts | Условия личных проектов. Перед использованием кадра проверить его происхождение и права автора. |
| [Руководство для ПК](https://eaassets-a.akamaihd.net/eahelp/manuals/dragon-age-origins-manuals_PC.pdf) | BioWare / EA | Сверка механик. Собственный текст и ссылка. |
| [Подготовка игры](https://steamcommunity.com/sharedfiles/filedetails/?id=3306364602) | foreveralone, Steam | Имена утилит и параметров, признаки модулей. Инструкции адаптированы. Внешние архивы не проверены. |
| Русское руководство для ПК, страницы PDF 6, 17–18 | BioWare / EA, предоставленный экземпляр | Сверка паузы и тактик. PDF не включён в сборку. |
| [4GB Patch](https://ntcore.com/software/4gb-patch/) | NTCore | Авторская страница. Совместимость с конкретной сборкой игры не подтверждена. |
| [Языковые параметры](https://forums.ea.com/discussions/dragon-age-franchise-discussion-en/change-the-language-from-germany-to-english-on-dragon-age-origins/7237196/replies/7237200) | EA Forums, обсуждение игроков | Пример en-us. Состав языковых файлов зависит от установки. |
| [FtG UI](https://www.nexusmods.com/dragonage/mods/73?tab=docs) | Nexus Mods, документация автора | Страница найдена в поиске, прямой запрос не прошёл. |
| [Qwinn](https://www.nexusmods.com/dragonage/mods/4689), [Blick](https://www.nexusmods.com/dragonage/mods/6558), [Community Patch](https://www.nexusmods.com/dragonage/mods/7165) | Авторы модификаций, Nexus Mods | Поиск подтвердил названия и адреса. Страницы напрямую недоступны при проверке. Совместимость с RU и комбинации требуют отдельной проверки. |

Рамки и оформление созданы в XAML. В сборке нет игровых изображений, генераций, сторонних шрифтов и файлов модов. Для будущего кадра фиксировать оригинал, автора, условия использования, дату проверки и способ атрибуции.

Дополнительные источники каталога 0.2.1 (этап 1; локальная проверка не устанавливает версии пакетов):
- [Классические DLC EA](https://help.ea.com/en/articles/orders-and-rewards/dlc-for-classic-games/) — официальная справка EA; не подтверждает доступность DLC конкретной установки.
- [Patch FixRuDAO](https://www.nexusmods.com/dragonage/mods/5061) — Tomcraft991, версия 1.0.4b по исследованию. [Patch FixMultiDAO](https://www.nexusmods.com/dragonage/mods/4959) — Tomcraft991, 1.06b, точное соответствие пакета Steam-руководству не установлено. FixRuDAO не проверен; проверен только конкретный MultiDAO ниже. Архивы не распространяются. Не совмещать без отдельной проверки.
- FtG UI — FollowTheGourd, 2.1 по исследованию, опционально. Условия распространения конкретного архива требуют отдельной проверки.
- Русификации, промо-предметы и A Tale of Orzammar перечислены по руководству Steam; версии/права на распространение не установлены. Ни одного такого файла каталог не включает.

Проверенный профиль MultiDAO 1.06b: [официальный файл Nexus](https://www.nexusmods.com/dragonage/mods/4959?tab=files&file_id=1000008245), Tomcraft991. SHA-256 RAR, точный манифест четырёх ERF и авторское назначение Documents override сверены; см. README. Файлы не распространяются. Module_3 (изменение баланса стрел/болтов) исключён. Источники NTFS-проверок: [FILE_STREAM_INFO](https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_stream_info), [GetFileInformationByHandleEx](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getfileinformationbyhandleex), [GetSecurityInfo](https://learn.microsoft.com/windows/win32/api/aclapi/nf-aclapi-getsecurityinfo), [FILE_RENAME_INFO](https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_rename_info).

Среда выполнения Windows: [классификация лицензий .NET на Windows](https://github.com/dotnet/core/blob/main/license-information-windows.md), [.NET Library](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm), [Windows SDK](https://learn.microsoft.com/en-us/legal/windows-sdk/license), [REDIST](https://learn.microsoft.com/en-us/legal/windows-sdk/redist), [политика конфиденциальности Microsoft](https://privacy.microsoft.com/privacystatement). Переносимый EXE включает среду выполнения; её лицензии отличаются от лицензирования DAO Guide. Локальный текст .NET Library из установленного SDK включён в `packaging/RuntimeTerms.txt`, оригинальные уведомления из восстановленных пакетов собираются при выпуске. Пользователю требуется явное согласие с применимыми условиями; Windows SDK приведён официальной ссылкой. Отдельная лицензия на исходный код DAO Guide этим не устанавливается.

Маршрут Origins (0.3.0): собственное авторское прохождение мага-человека на «Кошмаре», оригинальные формулировки; внешние источники указаны непосредственно в каждой карточке Content/route.ru.json. RouteRegistry допускает проверенные страницы Prima Games и GameBanshee по HTTPS, наряду с прежними источниками. Закрытые карточки и источники скрываются до явного выбора точного этапа. Содержимое игровых ресурсов и сторонние файлы не распространяются.

Иконка DAO Guide: оригинальное оформление (бордовый щит и открытая книга), созданное для приложения; воспроизводится packaging/CreateIcon.ps1. Не использует логотипы или изображения BioWare/EA.
