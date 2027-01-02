using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace DaoGuide;

public partial class MainWindow
{
    private void PickPackageRoot(TextBlock status)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку Packages с подготовленными наборами" };
        if (dialog.ShowDialog(this) == true) TryStep(() => { packageRoot = Preparation.SafePath(dialog.FolderName); wizard?.SetPackageRoot(packageRoot); wizard?.Save(WizardPath); status.Text = "Папка пакетов выбрана."; }, status);
    }

    private string? PreparedFolder(string id, TextBlock status)
    {
        var folder = Path.Combine(packageRoot, id);
        if (Directory.Exists(folder)) return folder;
        PickPackageRoot(status);
        folder = Path.Combine(packageRoot, id);
        if (Directory.Exists(folder)) return folder;
        status.Text = "Нет файлов: нужен подготовленный набор " + id + " в папке Packages. Можно пропустить.";
        return null;
    }

    private CheckBox ChoiceCheck(string label, bool selected = false)
    {
        return new CheckBox { Content = Text(label), IsChecked = selected, Margin = new Thickness(0, 3, 0, 3) };
    }

    private void RunDazipPrepared(Preparation prep, string id, Panel instructions, TextBlock status)
    {
        instructions.Children.Clear();
        if (prep.IsGameRunning) { status.Text = "Закройте игру и лаунчер."; return; }
        var folder = PreparedFolder(id, status); if (folder == null) return;
        var service = new DazipCacheService(prep);
        WizardOperation("Проверка набора", _ => service.PreviewPrepared(id, folder), preview =>
        {
            if (preview.State is not (DazipCacheState.Ready or DazipCacheState.AlreadyCached) || preview.Target == null)
            { status.Text = "Требуется действие: " + preview.Message; return; }
            if (!Confirm("Подготовить выбранные DAZIP?", preview.Target, $"Файлов: {preview.Files.Count}. Используйте только файлы, на которые у вас есть право. Копирование в локальный кэш; затем установите их через DAUpdater.")) return;
            WizardOperation("Подготовка DAZIP", _ => service.CachePrepared(id, folder, true), result =>
            {
                if (result.State is not (DazipCacheState.Cached or DazipCacheState.AlreadyCached) || result.Target == null)
                { status.Text = "Требуется действие: " + result.Message; return; }
                status.Text = "Готово к ручной установке · ещё не установлено в игру.";
                string target = result.Target;
                instructions.Children.Add(Text("1. Откройте DAUpdater. 2. Выберите подготовленные DAZIP из указанной папки. 3. Нажмите установку выбранных и закройте утилиту."));
                instructions.Children.Add(Text(target));
                instructions.Children.Add(Button("Открыть папку DAZIP", () => TryStep(() => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }), status), "Link"));
                instructions.Children.Add(Primary("Открыть DAUpdater", () => TryStep(() =>
                {
                    var runner = new PreparationToolRunner(prep);
                    if (prep.IsGameRunning) { status.Text = "Закройте игру и лаунчер."; return; }
                    if (Confirm("Открыть DAUpdater?", runner.PathFor(GameTool.Daupdater), "Проверьте утилиту через Steam; выбирайте подготовленные файлы вручную.")) runner.Run(GameTool.Daupdater, true);
                }, status)));
            }, status, false);
        }, status, false);
    }

    private void PreparedDazipPanel(Preparation prep, string id, string title, string description)
    {
        Page.Children.Add(Text(title, "Subheading"));
        Page.Children.Add(Text(description));
        var status = Text(Directory.Exists(Path.Combine(packageRoot, id)) ? "Пакет найден." : "Нет подготовленного пакета.");
        var instructions = new StackPanel();
        Page.Children.Add(Primary(id == "tale-orzammar" ? "Подготовить приключение" : "Подготовить бонусные DLC", () => RunDazipPrepared(prep, id, instructions, status)));
        Page.Children.Add(status); Page.Children.Add(instructions);
    }

    private void PreparedRussianPanel(Preparation prep)
    {
        var text = ChoiceCheck("Русский текст основной игры", true);
        var voice = ChoiceCheck("Русская озвучка основной игры", true);
        var video = ChoiceCheck("Русские ролики и сцены");
        var dlc = ChoiceCheck("Русский перевод DLC");
        foreach (var check in new[] { text, voice, video, dlc }) Page.Children.Add(check);
        var status = Text("Выберите нужные компоненты.");
        var instructions = new StackPanel();
        var engine = new BaseRuTransaction(prep);
        var dlcStatus = Text(""); dlcStatus.Visibility = Visibility.Collapsed;
        void InstallDlc() { if (dlc.IsChecked == true) { dlcStatus.Visibility = Visibility.Visible; RunDazipPrepared(prep, "ru-dlc", instructions, dlcStatus); } }
        void OfferDlcOnly()
        {
            if (dlc.IsChecked == true && Confirm("Продолжить только с переводом DLC?", "Основная игра", "Выбранные файлы основной игры не были установлены. Вы можете подготовить перевод DLC отдельно.")) InstallDlc();
        }
        void SetLanguage()
        {
            if (!File.Exists(prep.Ini)) { status.Text += "\nВыберите русский язык в настройках после первого запуска игры."; return; }
            TryStep(() =>
            {
                var plan = prep.Plan(text.IsChecked == true ? "ru-ru" : null, voice.IsChecked == true ? "ru-ru" : null, null);
                if (plan.Changes.Count != 0 && Confirm("Включить выбранный русский язык?", prep.Ini, string.Join("\n", plan.Changes)))
                { prep.Apply(plan); status.Text += "\nЯзык в настройках изменён."; }
            }, status);
        }
        Page.Children.Add(Primary("Установить выбранное", () =>
        {
            instructions.Children.Clear(); dlcStatus.Text = ""; dlcStatus.Visibility = Visibility.Collapsed;
            if (prep.IsGameRunning) { status.Text = "Закройте игру и лаунчер."; return; }
            var selection = new BaseRuSelection(text.IsChecked == true, voice.IsChecked == true, video.IsChecked == true);
            if (text.IsChecked != true && voice.IsChecked != true && video.IsChecked != true)
            {
                if (dlc.IsChecked == true) InstallDlc(); else status.Text = "Ничего не выбрано.";
                return;
            }
            var folder = PreparedFolder("base-ru", status); if (folder == null) { OfferDlcOnly(); return; }
            WizardOperation("Проверка выбранных компонентов", token => engine.PreviewPrepared(folder, selection, token), preview =>
            {
                if (preview.State == PackageResult.NoChanges) { status.Text = "Без изменений · выбранные файлы уже совпадают."; SetLanguage(); InstallDlc(); return; }
                if (preview.State != PackageResult.Prepared) { status.Text = "Требуется действие: " + preview.Message; if (preview.State != PackageResult.NeedsRecovery) OfferDlcOnly(); return; }
                if (!Confirm("Установить выбранный перевод?", prep.Game, $"Новых файлов: {preview.NewFiles}; уже совпадают: {preview.IdenticalFiles}. Используйте только законно полученный пакет. Отличающиеся файлы не заменяются; игра и лаунчер должны быть закрыты.")) { status.Text = "Основной перевод не установлен: отменено."; OfferDlcOnly(); return; }
                WizardOperation("Установка русского языка", token => engine.ApplyPrepared(folder, selection, token, preview), result =>
                {
                    status.Text = result.State == PackageResult.Committed ? "Выбранные файлы установлены." : LocalState(result.State) + ": " + result.Message;
                    if (result.State is PackageResult.Committed or PackageResult.NoChanges) { SetLanguage(); InstallDlc(); }
                    else if (result.State == PackageResult.NeedsRecovery) instructions.Children.Add(Text("Откройте журнал восстановления ниже. ID: " + result.Id));
                }, status, true);
            }, status, true);
        }));
        Page.Children.Add(status); Page.Children.Add(dlcStatus); Page.Children.Add(instructions);
        Page.Children.Add(Button("Выбрать другую папку Packages", () => PickPackageRoot(status), "Link"));
        var advanced = new Expander { Header = "Журнал и восстановление русского языка", Margin = new Thickness(0, 8, 0, 8) };
        var journal = new StackPanel(); advanced.Content = journal; Page.Children.Add(advanced);
        advanced.Expanded += (_, _) => { if (journal.Children.Count == 0) BaseRuRecoveryPanel(prep, engine, journal); };
    }

    private void BaseRuRecoveryPanel(Preparation prep, BaseRuTransaction engine, Panel panel)
    {
        var status = Text("");
        var transaction = new ComboBox { IsEditable = true, Foreground = SystemColors.ControlTextBrush, ItemTemplate = (DataTemplate)FindResource("ChoiceText"), Margin = new Thickness(0, 6, 0, 6) };
        System.Windows.Automation.AutomationProperties.SetName(transaction, "ID транзакции русского пакета");
        TryStep(() => transaction.ItemsSource = engine.ListTransactions(), status); panel.Children.Add(transaction);
        void Show(BaseRuOutcome outcome) => status.Text = LocalState(outcome.State) + ": " + outcome.Message + "\nID: " + outcome.Id;
        panel.Children.Add(Button("Проверить запись", () => { string id = transaction.Text; WizardOperation("Проверка журнала", _ => engine.Inspect(id), Show, status, false); }));
        panel.Children.Add(Button("Продолжить прерванную установку", () => { string id = transaction.Text; if (Confirm("Продолжить транзакцию?", prep.Game, id)) WizardOperation("Восстановление", _ => engine.Resume(id), Show, status, false); }));
        panel.Children.Add(Button("Откатить выбранное", () => { string id = transaction.Text; if (Confirm("Откатить проверенные установленные файлы?", prep.Game, id + "\nКонфликтующие файлы не удаляются.")) WizardOperation("Откат", _ => engine.Rollback(id), Show, status, false); }));
        panel.Children.Add(status);
    }

    private void CompactLaaPanel(Preparation prep)
    {
        Page.Children.Add(Text("4GB · меньше проблем с памятью", "Subheading"));
        Page.Children.Add(Text("Рекомендуется для 64-битной Windows. Мастер изменяет только флаг LAA."));
        var shortcut = ChoiceCheck("Создать ярлык игры на рабочем столе"); Page.Children.Add(shortcut);
        var status = Text(""); var patch = new LaaPatch(prep);
        void Shortcut() { if (shortcut.IsChecked == true) { var outcome = GameDesktopShortcut.Create(prep); status.Text += "\n" + outcome.Message; } }
        Page.Children.Add(Primary("Установить 4GB", () =>
        {
            if (prep.IsGameRunning) { status.Text = "Закройте игру и лаунчер."; return; }
            WizardOperation("Проверка 4GB", _ => patch.Preview(), plan =>
            {
                if (plan.AlreadyEnabled) { status.Text = "4GB уже включён."; Shortcut(); return; }
                if (!Confirm("Включить 4GB с резервной копией?", plan.Path, "Будет изменён только флаг LAA.")) return;
                WizardOperation("Установка 4GB", _ => patch.Apply(plan), outcome =>
                {
                    status.Text = outcome.State == PackageResult.Committed ? "4GB установлен." : LocalState(outcome.State) + ": " + outcome.Message;
                    if (outcome.State is PackageResult.Committed or PackageResult.NoChanges) Shortcut();
                }, status, false);
            }, status, false);
        }));
        Page.Children.Add(status);
        var recovery = new Expander { Header = "Дополнительная диагностика и восстановление 4GB", Margin = new Thickness(0, 6, 0, 6) };
        var panel = new StackPanel(); recovery.Content = panel; Page.Children.Add(recovery);
        recovery.Expanded += (_, _) => { if (panel.Children.Count == 0) LaaRecoveryPanel(prep, panel); };
    }
}