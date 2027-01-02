using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace DaoGuide;

public partial class MainWindow
{
    private SetupWizard? wizard;
    private bool advancedPreparation;
    private string WizardPath => Path.Combine(Path.GetDirectoryName(path)!, "setup-wizard.json");

    private void ShowPreparation()
    {
        if (advancedPreparation)
        {
            Page.Children.Add(Button("Вернуться в мастер подготовки", () => { advancedPreparation = false; Render(); }));
            ShowAdvancedPreparation();
            return;
        }
        try { if (wizard == null) { wizard = SetupWizard.Load(WizardPath); if (wizard.Game.Length > 0) gamePath = wizard.Game; if (wizard.Documents.Length > 0) documentsPath = wizard.Documents; } }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Page.Children.Add(Text("Не удалось прочитать состояние мастера. Не меняем локальные файлы. " + ex.Message));
            Page.Children.Add(Button("Расширенная диагностика", () => { advancedPreparation = true; Render(); }));
            return;
        }
        var state = wizard;
        var store = Path.GetDirectoryName(path)!;
        var prep = state.ValidateResume(store);
        var step = SetupWizard.Steps[state.Index];
        Page.Children.Add(Text($"Мастер подготовки · шаг {state.Index + 1} из {SetupWizard.Steps.Count}", "Subheading"));
        Page.Children.Add(Text(step.Title, "Heading"));
        Page.Children.Add(new ProgressBar { Minimum = 0, Maximum = SetupWizard.Steps.Count, Value = state.Index + 1, Height = 8, Foreground = (System.Windows.Media.Brush)FindResource("Gold"), Background = (System.Windows.Media.Brush)FindResource("Slate"), Margin = new Thickness(0, 0, 0, 12) });
        Page.Children.Add(Text("Мастер ничего не запускает без подтверждения. Ручная отметка не доказывает установку."));
        if (state.Recovered) Page.Children.Add(Text("Повреждено сохранение мастера. Оригинал будет оставлен в отдельной копии при сохранении проверенных папок."));
        var reminders = SetupWizardPreferences.Read(Path.Combine(store, "setup-preferences.txt"));
        if (reminders.Count > 0) Page.Children.Add(Text("Выбрано в установщике как напоминание: " + string.Join("; ", SetupWizard.Steps.Where(s => reminders.Contains(s.Id)).Select(s => s.Title)) + ". Эти шаги ещё не выполнены."));
        var overview = new Expander { Header = "Все 8 шагов и отметки", Margin = new Thickness(0, 8, 0, 8) };
        var list = new StackPanel();
        for (int i = 0; i < SetupWizard.Steps.Count; i++)
            list.Children.Add(Text($"{i+1}. {SetupWizard.Steps[i].Title} · {CompletionLabel(state.CompletionAt(i))}"));
        overview.Content = list;
        Page.Children.Add(overview);
        var notice = Text("");
        void SaveRender(Action action)
        {
            TryStep(() => { action(); state.Save(WizardPath); Render(); }, notice);
        }
        if (state.Index == 0)
        {
            var game = FolderField("Папка игры", gamePath);
            var docs = FolderField("Папка BioWare\\Dragon Age", documentsPath);
            game.TextChanged += (_, _) => gamePath = game.Text;
            docs.TextChanged += (_, _) => documentsPath = docs.Text;
            Page.Children.Add(Text("Проверьте, что корневая папка игры содержит bin_ship и packages. Если папки документов ещё нет, самостоятельно запустите игру один раз и закройте её."));
            Page.Children.Add(Button("Найти в библиотеках Steam", () => TryStep(() =>
            {
                string? steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (string.IsNullOrWhiteSpace(steam)) throw new IOException("Steam не найден. Укажите папку вручную.");
                var matches = Preparation.FindGames(steam);
                if (matches.Count == 1) game.Text = matches[0];
                else if (matches.Count == 0) notice.Text = "Игра не найдена. Укажите папку вручную.";
                else
                {
                    var choices = new ComboBox { ItemsSource = matches, SelectedIndex = 0 };
                    choices.SelectionChanged += (_, _) => { if (choices.SelectedItem is string value) game.Text = value; };
                    game.Text = matches[0];
                    Page.Children.Insert(Page.Children.IndexOf(notice), choices);
                }
            }, notice)));
            Page.Children.Add(Button("Проверить папки и продолжить →", () => SaveRender(() =>
            {
                var newlySelected = new Preparation(game.Text, docs.Text, store);
                state.AcceptPaths(newlySelected);
                gamePath = newlySelected.Game; documentsPath = newlySelected.Documents;
            })));
        }
        else if (prep != null)
        {
            gamePath = prep.Game; documentsPath = prep.Documents;
            Page.Children.Add(Text("Папки проверены. Изменение путей сбросит следующие отметки."));
            Page.Children.Add(Button("Изменить папки", () => SaveRender(state.OpenPaths), "Link"));
            var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
            actions.Children.Add(Button("← Назад", () => SaveRender(state.Back)));
            actions.Children.Add(Button(state.Index == 7 ? "Закончить без ручной проверки" : "Пропустить шаг →", () => SaveRender(() => state.Advance(WizardCompletion.Skipped))));
            Page.Children.Add(actions);
            Page.Children.Add(notice);
            switch (state.Index)
            {
                case 1:
                    Page.Children.Add(Text("Для чего: восстановление регистрации уже принадлежащих вам дополнений Ultimate Edition. Сначала проверьте целостность файлов Steam; не используйте чужие ключи или замену файлов лицензии."));
                    ToolCard(prep, GameTool.DlcRegistration, "1. Обновить список дополнений", notice);
                    ToolCard(prep, GameTool.DlcService, "2. Установить службу DLC", notice);
                    Page.Children.Add(Button("Официальная справка EA о дополнениях ↗", () => External("https://help.ea.com/en/articles/orders-and-rewards/dlc-for-classic-games/"), "Link"));
                    break;
                case 2:
                    Page.Children.Add(Text("Для чего: официальные бонусы, предметы и небольшие дополнения из выбранных вами легальных локальных DAZIP. Файлы издателя не встроены в программу."));
                    DazipCachePanel(prep, "promo-dlc");
                    LocalDazipSelection(notice);
                    DazipInstructions(prep, notice);
                    break;
                case 3:
                    Page.Children.Add(Text("Для чего: русский текст и озвучка основной игры. Если ваша версия уже содержит нужный язык, ничего копировать не требуется. Наличие папки не доказывает полноту перевода."));
                    ShowWizardComponents(prep, "localisation-base");
                    LocalFolderSelection("Папка с распакованным локальным переводом", notice);
                    Page.Children.Add(Text("Пока доступна проверка признаков и ручная инструкция, а не установка произвольных архивов. Не заменяйте существующие файлы вслепую. Проверку языка и заставок можно выполнить на последнем шаге."));
                    break;
                case 4:
                    Page.Children.Add(Text("Для чего: русские тексты отдельных DLC. Перевод текста не гарантирует русскую озвучку DLC. Пользуйтесь только локальными файлами, на которые у вас есть права."));
                    ShowWizardComponents(prep, "localisation-dlc");
                    DazipCachePanel(prep, "ru-dlc");
                    LocalDazipSelection(notice);
                    DazipInstructions(prep, notice);
                    break;
                case 5:
                    Page.Children.Add(Text("Необязательное отдельное приключение A Tale of Orzammar. Можно пропустить, если оно не требуется. Официальное наличие/работоспособность проверяется в игре."));
                    ShowWizardComponents(prep, "tale");
                    DazipCachePanel(prep, "tale-orzammar");
                    LocalDazipSelection(notice);
                    DazipInstructions(prep, notice);
                    break;
                case 6:
                    Page.Children.Add(Text("Рекомендуемый порядок: сначала восстановите DLC и нужные языковые файлы; затем выберите один набор исправлений, после него — интерфейс и только при необходимости LAA. FixRuDAO и MultiDAO не совмещайте."));
                    ShowWizardComponents(prep, "fix-ru", "fix-multi", "ftg", "laa");
                    Page.Children.Add(Text("MultiDAO ниже — единственный ранее проверенный профиль автоматической установки. Для остальных компонентов следуйте оригинальным инструкциям автора и делайте резервные копии."));
                    MultiInstallPanel(prep, Page);
                    break;
                case 7:
                    Page.Children.Add(Text("Выберите только языки, которые действительно установлены. Сначала просмотрите план, затем самостоятельно подтвердите изменение INI. Игра и настройки должны быть закрыты."));
                    if (File.Exists(prep.Ini)) SettingsPlan(prep, Page, Render);
                    else Page.Children.Add(Text("DragonAge.ini ещё не найден. Запустите игру самостоятельно один раз и закройте её."));
                    Page.Children.Add(Text("Итоговая проверка", "Subheading"));
                    TryStep(() => Page.Children.Add(Text(string.Join("\n", prep.Diagnostics()))), notice);
                    Page.Children.Add(Text("Проверьте доступность купленных DLC, нужный язык, интерфейс и запуск самостоятельно. Отметки мастера не доказывают, что всё установлено."));
                    break;
            }
            var diagnostics = new Expander { Header = "Свежие локальные признаки · не проверка работы игры", Margin = new Thickness(0, 8, 0, 8) };
            TryStep(() => diagnostics.Content = Text(string.Join("\n", prep.Diagnostics())), notice);
            Page.Children.Add(diagnostics);
            Page.Children.Add(Button("Перепроверить текущий шаг", () => { state.Retry(); SaveRender(() => { }); }));
            var done = Button(state.Index == 7 ? "Завершить · подтверждено вручную" : "Продолжить · подтверждено вручную →",
                () => SaveRender(() => state.Advance(WizardCompletion.Manual)));
            done.SetResourceReference(BackgroundProperty, "Wine");
            Page.Children.Add(done);
            if (state.Finished) Page.Children.Add(Text("Мастер завершён. Можно вернуться к любому предыдущему шагу; сохранённые отметки не заменяют новую проверку.", "Subheading"));
        }
        if (!Page.Children.Contains(notice)) Page.Children.Add(notice);
        Page.Children.Add(Button("Расширенная диагностика и настройки", () => { advancedPreparation = true; Render(); }, "Link"));
        Page.Children.Add(Text("Порядок адаптирован из руководства Steam: foreveralone(уже нет), GavaecV, medfak1c. Руководство помечено Steam как удалённое/несовместимое; используем собственные инструкции, без копирования изображений или файлов."));
        Page.Children.Add(Button("Историческое руководство Steam ↗", () => External("https://steamcommunity.com/sharedfiles/filedetails/?id=3306364602"), "Link"));
    }

    private static string CompletionLabel(WizardCompletion completion) => completion switch
    {
        WizardCompletion.Manual => "отметка пользователя",
        WizardCompletion.Skipped => "пропущен",
        _ => "не завершён"
    };

    private void ShowWizardComponents(Preparation prep, params string[] ids)
    {
        foreach (var item in prep.ComponentCatalog().Where(item => ids.Contains(item.Component.Id)))
        {
            Page.Children.Add(Text(item.Component.Title, "Subheading"));
            Page.Children.Add(Text(item.Evidence + "\n" + item.Component.Note + "\n" + item.Component.Rights));
            Page.Children.Add(Button("Источник / инструкция ↗", () => External(item.Component.SourceUrl), "Link"));
        }
    }

    private void ToolCard(Preparation prep, GameTool tool, string title, TextBlock notice)
    {
        Page.Children.Add(Text(title, "Subheading"));
        var runner = new PreparationToolRunner(prep);
        TryStep(() =>
        {
            var local = runner.PathFor(tool);
            Page.Children.Add(Text(local));
            if (!File.Exists(local)) { Page.Children.Add(Text("Не найден. Проверьте целостность установки Steam.")); return; }
            Page.Children.Add(Text("Обнаружен локальный файл; подлинность не доказана. Запускайте только после самостоятельной проверки Steam. Старые утилиты могут быть без цифровой подписи."));
            Page.Children.Add(Button("Открыть " + Path.GetFileName(local), () => TryStep(() =>
            {
                if (!Confirm("Запустить именно эту утилиту игры?", local,
                    "Она может изменить регистрацию DLC или служебные файлы. Запуск без параметров и без повышения прав; подтвердите только после проверки источника.")) return;
                if (runner.Run(tool, true)) notice.Text = "Утилита запущена. Завершите её работу, затем нажмите «Перепроверить текущий шаг».";
            }, notice)));
            Page.Children.Add(Button("Показать файл в Проводнике", () => TryStep(() =>
            {
                var current = runner.PathFor(tool);
                if (!File.Exists(current)) throw new IOException("Файл больше не найден.");
                var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
                info.ArgumentList.Add("/select," + current);
                Process.Start(info);
            }, notice), "Link"));
        }, notice);
    }
    private void LocalDazipSelection(TextBlock notice)
    {
        var selection = Text("Файлы не выбраны.");
        Page.Children.Add(Button("Выбрать локальные DAZIP", () => TryStep(() =>
        {
            var dialog = new OpenFileDialog { Filter = "DAZIP (*.dazip)|*.dazip", CheckFileExists = true, Multiselect = true };
            if (dialog.ShowDialog(this) != true) return;
            var files = dialog.FileNames.Select(p => Preparation.SafePath(p)).ToArray();
            if (files.Length > 30 || files.Any(p => !Path.GetExtension(p).Equals(".dazip", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Выберите не более 30 локальных DAZIP.");
            selection.Text = "Выбрано для ручного шага, происхождение и содержимое ещё не подтверждены:\n"
                + string.Join("\n", files.Select(p => Path.GetFileName(p) + " · " + new FileInfo(p).Length + " байт"));
            notice.Text = "Файлы не перемещены. Выберите их самостоятельно в DAUpdater.";
        }, notice)));
        Page.Children.Add(selection);
    }

    private void LocalFolderSelection(string label, TextBlock notice)
    {
        var input = FolderField(label, "");
        Page.Children.Add(Button("Проверить выбранную папку (без копирования)", () => TryStep(() =>
        {
            if (!Directory.Exists(Preparation.SafePath(input.Text))) throw new IOException("Папка не найдена.");
            notice.Text = "Папка существует. Содержимое и источник пока не подтверждены; файлы не копировались.";
        }, notice)));
    }

    private void DazipInstructions(Preparation prep, TextBlock notice)
    {
        Page.Children.Add(Text("DAUpdater: порядок действий", "Subheading"));
        // Original schematic, not copied screenshots and not a simulation of DAUpdater's real UI.
        string[] instructions = ["Закройте игру.", "Откройте DAUpdater из выбранной папки игры.",
            "В DAUpdater выберите свои проверенные DAZIP и нужные позиции.",
            "Установите вручную в утилите. Не перемещайте всю папку AddIns и не удаляйте модули.",
            "Закройте DAUpdater и перепроверьте признаки. Проверьте доступность в игре."];
        for (int i = 0; i < instructions.Length; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var number = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
                Background = (System.Windows.Media.Brush)FindResource("Wine"), Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock { Text = (i + 1).ToString(), FontSize = 17, TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = (System.Windows.Media.Brush)FindResource("Gold") } };
            DockPanel.SetDock(number, Dock.Left);
            row.Children.Add(number); row.Children.Add(Text(instructions[i])); Page.Children.Add(row);
        }
        ToolCard(prep, GameTool.Daupdater, "DAUpdater · ручной выбор пакетов", notice);
    }
}