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
    private string packageRoot = Path.Combine(AppContext.BaseDirectory, "Packages");

    private void ShowPreparation()
    {
        try { if (wizard == null) { wizard = SetupWizard.Load(WizardPath); if (wizard.Game.Length > 0) gamePath = wizard.Game; if (wizard.Documents.Length > 0) documentsPath = wizard.Documents; if (wizard.PackageRoot.Length > 0) packageRoot = wizard.PackageRoot; } }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Page.Children.Add(Text("Не удалось прочитать состояние мастера: " + ex.Message));
            return;
        }
        var state = wizard;
        var store = Path.GetDirectoryName(path)!;
        if (TryMissingLaaRecovery(state, store)) return;
        if (advancedPreparation)
        {
            Page.Children.Add(Button("← Вернуться к мастеру", () => { advancedPreparation = false; Render(); }));
            ShowAdvancedPreparation();
            return;
        }
        var prep = state.ValidateResume(store);
        int currentPage = state.PageIndex;
        Page.Children.Add(Text($"Подготовка игры · {currentPage + 1} из 5", "Subheading"));
        Page.Children.Add(Text(SetupWizard.PageTitles[currentPage], "Heading"));
        Page.Children.Add(new ProgressBar { Minimum = 0, Maximum = 5, Value = currentPage + 1, Height = 6, Background = (System.Windows.Media.Brush)FindResource("Slate"), Foreground = (System.Windows.Media.Brush)FindResource("Gold"), Margin = new Thickness(0, 0, 0, 12) });
        if (state.Recovered) Page.Children.Add(Text("Состояние мастера повреждено. При сохранении будет оставлена резервная копия."));
        var notice = Text("");
        void SaveRender(Action action) => TryStep(() => { action(); state.Save(WizardPath); Render(); }, notice);
        if (currentPage == 0)
        {
            Page.Children.Add(Text("Укажите, где установлена игра и где хранятся её настройки и сохранения."));
            var game = FolderField("Папка игры", gamePath);
            var docs = FolderField("Папка BioWare\\Dragon Age", documentsPath);
            game.TextChanged += (_, _) => gamePath = game.Text;
            docs.TextChanged += (_, _) => documentsPath = docs.Text;
            Page.Children.Add(Button("Найти игру в Steam", () => TryStep(() =>
            {
                string? steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (string.IsNullOrWhiteSpace(steam)) throw new IOException("Steam не найден. Выберите папку вручную.");
                var matches = Preparation.FindGames(steam);
                if (matches.Count == 1) game.Text = matches[0];
                else if (matches.Count == 0) notice.Text = "Игра не найдена. Выберите папку вручную.";
                else
                {
                    var choices = new ComboBox { ItemsSource = matches, SelectedIndex = 0 };
                    choices.SelectionChanged += (_, _) => { if (choices.SelectedItem is string value) game.Text = value; };
                    game.Text = matches[0];
                    Page.Children.Insert(Page.Children.IndexOf(notice), choices);
                }
            }, notice)));
            Page.Children.Add(Primary("Проверить и продолжить →", () => SaveRender(() =>
            {
                var selected = new Preparation(game.Text, docs.Text, store);
                state.AcceptPaths(selected); gamePath = selected.Game; documentsPath = selected.Documents;
            })));
        }
        else if (prep != null)
        {
            gamePath = prep.Game; documentsPath = prep.Documents;
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            actions.Children.Add(Button("← Назад", () => SaveRender(state.BackPage)));
            actions.Children.Add(Button("Изменить папки", () => SaveRender(state.OpenPaths), "Link"));
            actions.Children.Add(Button("FAQ", ShowPreparationFaq, "Link"));
            Page.Children.Add(actions);
            var reminders = SetupWizardPreferences.Read(Path.Combine(store, "setup-preferences.txt"));
            var suggested = currentPage switch { 1 => new[] { "dlc", "bonus", "tale" }, 2 => new[] { "base-ru", "dlc-ru" }, 3 => new[] { "fixes" }, _ => Array.Empty<string>() };
            var chosen = SetupWizard.Steps.Where(s => suggested.Contains(s.Id) && reminders.Contains(s.Id)).Select(s => s.Title).ToArray();
            if (chosen.Length > 0) Page.Children.Add(Text("Отмечено в Setup: " + string.Join(", ", chosen)));
            switch (currentPage)
            {
                case 1:
                    Page.Children.Add(Text("Восстановите купленные DLC и добавьте нужные бонусные приключения."));
                    var tools = new Expander { Header = "Восстановить купленные DLC (Steam)", Margin = new Thickness(0, 8, 0, 8) };
                    var toolPanel = new StackPanel(); tools.Content = toolPanel; Page.Children.Add(tools);
                    ToolCard(prep, GameTool.DlcRegistration, "1. Обновить список DLC", notice, toolPanel);
                    ToolCard(prep, GameTool.DlcService, "2. Установить службу DLC", notice, toolPanel);
                    PreparedDazipPanel(prep, "promo-dlc", "Бонусные дополнения", "Предметы и небольшие дополнения.");
                    PreparedDazipPanel(prep, "tale-orzammar", "A Tale of Orzammar", "Отдельное приключение; необязательно.");
                    break;
                case 2:
                    Page.Children.Add(Text("Выберите, что перевести на русский. Английскую озвучку можно оставить."));
                    PreparedRussianPanel(prep);
                    break;
                case 3:
                    Page.Children.Add(Text("Необязательно: исправьте ошибки и улучшите удобство игры."));
                    CompactLaaPanel(prep);
                    Page.Children.Add(Text("Исправления (выберите один набор)", "Subheading"));
                    var fix = new ComboBox { ItemsSource = new[] { "Не устанавливать", "Patch FixRuDAO", "Patch FixMultiDAO" }, SelectedIndex = 0, Foreground = SystemColors.ControlTextBrush, ItemTemplate = (DataTemplate)FindResource("ChoiceText"), Margin = new Thickness(0, 5, 0, 5) };
                    var fixPanel = new StackPanel(); Page.Children.Add(fix); Page.Children.Add(fixPanel);
                    fix.SelectionChanged += (_, _) =>
                    {
                        fixPanel.Children.Clear();
                        if (fix.SelectedIndex == 1) { fixPanel.Children.Add(Text("Исправления для русской версии. Установите по инструкции автора.")); fixPanel.Children.Add(Button("Открыть Nexus ↗", () => External("https://www.nexusmods.com/dragonage/mods/5061"), "Link")); }
                        else if (fix.SelectedIndex == 2) MultiInstallPanel(prep, fixPanel);
                    };
                    Page.Children.Add(Text("FtG UI · удобный интерфейс", "Subheading"));
                    Page.Children.Add(Text("Масштаб интерфейса для современных экранов; устанавливается отдельно по инструкции автора."));
                    Page.Children.Add(Button("Открыть FtG UI на Nexus ↗", () => External("https://www.nexusmods.com/dragonage/mods/73"), "Link"));
                    break;
                case 4:
                    Page.Children.Add(Text(state.Finished ? "Мастер завершён." : "Подготовка почти завершена.", "Subheading"));
                    Page.Children.Add(Text("Запустите игру самостоятельно и проверьте язык и доступность купленных DLC."));
                    var ini = new Expander { Header = "Язык в настройках игры и вступительные ролики", Margin = new Thickness(0, 8, 0, 8) };
                    var settings = new StackPanel(); ini.Content = settings; Page.Children.Add(ini);
                    ini.Expanded += (_, _) => { if (settings.Children.Count == 0) { if (File.Exists(prep.Ini)) SettingsPlan(prep, settings, Render); else settings.Children.Add(Text("Настройки ещё не созданы. Запустите игру один раз и закройте её.")); } };
                    break;
            }
            if (currentPage != 4 || !state.Finished)
            {
                Page.Children.Add(currentPage == 4 ? Primary("Завершить", () => SaveRender(() => state.AdvancePage(WizardCompletion.Manual))) : Button("Далее →", () => SaveRender(() => state.AdvancePage(WizardCompletion.Manual))));
                if (currentPage != 4) Page.Children.Add(Button("Пропустить этот этап", () => SaveRender(() => state.AdvancePage(WizardCompletion.Skipped)), "Link"));
            }
            var diagnostics = new Expander { Header = "Диагностика (дополнительные сведения)", Margin = new Thickness(0, 8, 0, 8) };
            diagnostics.Expanded += (_, _) => { if (diagnostics.Content == null) TryStep(() => diagnostics.Content = Text(string.Join("\n", prep.Diagnostics())), notice); };
            Page.Children.Add(diagnostics);
        }
        Page.Children.Add(notice);
        if (currentPage == 0) Page.Children.Add(Button("FAQ · безопасность и источники", ShowPreparationFaq, "Link"));
        Page.Children.Add(Button("Расширенные настройки и диагностика", () => { advancedPreparation = true; Render(); }, "Link"));
    }

    private Button Primary(string label, Action action)
    {
        var button = Button(label, action); button.SetResourceReference(BackgroundProperty, "Wine"); return button;
    }

    private void ShowPreparationFaq()
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        void Entry(string title, string body) { panel.Children.Add(Text(title, "Subheading")); panel.Children.Add(Text(body)); }
        Entry("Где взять пакеты?", "В публичный установщик не включены чужие игровые файлы. Используйте законно полученные файлы в папке Packages рядом с программой или выберите локальную папку Packages. Исходный RAR для подготовленных наборов не требуется. Хеши сверяют известный набор, но не подтверждают авторство или права на распространение.");
        Entry("Что проверяет мастер?", "Размеры и SHA-256, безопасные пути, отсутствие конфликтов и запущенной игры или лаунчера. Перед изменениями вы подтверждаете краткий план. Журналы и резервные копии доступны в расширенных разделах. Проверка не гарантирует работу игры и доступность DLC; отметки этапов — только ваш прогресс.");
        Entry("DAZIP и DLC", "Проверенные файлы копируются только в локальный кэш. В DAUpdater выберите их и установите вручную. Не переносите все AddIns и не удаляйте модули. Для восстановления купленных DLC используйте только официальные утилиты своей установки Steam; при сомнениях проверьте целостность файлов.");
        Entry("4GB", "Меняется только флаг LAA поддерживаемого локального DaOrigins.exe с безопасной резервной копией. Это не изменение DRM. Подписанные или несовместимые файлы блокируются. 4GB не гарантирует отсутствие сбоев.");
        panel.Children.Add(Button("Официальная справка NTCore ↗", () => External("https://ntcore.com/software/4gb-patch/"), "Link"));
        panel.Children.Add(Button("Официальная справка EA ↗", () => External("https://help.ea.com/en/articles/orders-and-rewards/dlc-for-classic-games/"), "Link"));
        Entry("Благодарность", "Порядок адаптирован из руководства Steam: foreveralone(уже нет), GavaecV, medfak1c. Руководство помечено Steam как удалённое/несовместимое. Использованы собственные инструкции, без копирования изображений или файлов.");
        panel.Children.Add(Button("Историческое руководство Steam ↗", () => External("https://steamcommunity.com/sharedfiles/filedetails/?id=3306364602"), "Link"));
        var dialog = new Window { Owner = this, Title = "DAO Guide · FAQ", Width = 620, Height = 600, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (System.Windows.Media.Brush)FindResource("Smoke"), Foreground = (System.Windows.Media.Brush)FindResource("Ink"), Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, ShowInTaskbar = false };
        panel.Children.Add(Button("Закрыть", dialog.Close)); dialog.ShowDialog();
    }
    private void ToolCard(Preparation prep, GameTool tool, string title, TextBlock notice, Panel panel)
    {
        panel.Children.Add(Text(title, "Subheading"));
        var runner = new PreparationToolRunner(prep);
        TryStep(() =>
        {
            var local = runner.PathFor(tool);
            if (!File.Exists(local)) { panel.Children.Add(Text("Не найден. Проверьте целостность установки Steam.")); return; }
            panel.Children.Add(Button("Открыть " + Path.GetFileName(local), () => TryStep(() =>
            {
                if (!Confirm("Запустить именно эту утилиту игры?", local,
                    "Она может изменить регистрацию DLC или служебные файлы. Запуск без параметров и без повышения прав; подтвердите только после проверки источника.")) return;
                if (runner.Run(tool, true)) notice.Text = "Утилита открыта. Завершите её работу перед продолжением.";
            }, notice)));
            panel.Children.Add(Button("Показать файл в Проводнике", () => TryStep(() =>
            {
                var current = runner.PathFor(tool);
                if (!File.Exists(current)) throw new IOException("Файл больше не найден.");
                var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
                info.ArgumentList.Add("/select," + current);
                Process.Start(info);
            }, notice), "Link"));
        }, notice);
    }
}
