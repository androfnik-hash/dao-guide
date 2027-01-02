using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace DaoGuide;

public partial class MainWindow
{
    // Panel-local fields: a changed input invalidates the displayed plan, and a new preview is required.
    private TextBox WizardSourceField(Panel panel, string label, bool folder)
    {
        panel.Children.Add(Text(label));
        var input = new TextBox
        {
            FontSize = 16, Padding = new Thickness(8),
            Background = (System.Windows.Media.Brush)FindResource("Slate"),
            Foreground = (System.Windows.Media.Brush)FindResource("Ink"),
            CaretBrush = (System.Windows.Media.Brush)FindResource("Ink"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("Bronze")
        };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        var row = new DockPanel();
        var pick = Button(folder ? "Выбрать папку" : "Выбрать архив", () =>
        {
            if (folder)
            {
                var dialog = new OpenFolderDialog { Title = label };
                if (dialog.ShowDialog(this) == true) input.Text = dialog.FolderName;
            }
            else
            {
                var dialog = new OpenFileDialog { Filter = "Локальные архивы (*.rar;*.zip;*.7z)|*.rar;*.zip;*.7z|Все файлы|*.*", CheckFileExists = true, Multiselect = false };
                if (dialog.ShowDialog(this) == true) input.Text = dialog.FileName;
            }
        });
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(pick);
        row.Children.Add(input);
        panel.Children.Add(row);
        return input;
    }

    private void WizardOperation<T>(string title, Func<CancellationToken,T> work, Action<T> show, TextBlock result, bool cancelable)
    {
        using var cancellation = new CancellationTokenSource();
        var message = Text(cancelable
            ? "Проверка/подготовка выполняется. Можно запросить остановку до следующего этапа операции."
            : "Дождитесь завершения операции. Не закрывайте программу и не запускайте игру.");
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(message);
        var progressBar = new ProgressBar { Height = 8, IsIndeterminate = true, Margin = new Thickness(0, 15, 0, 15) };
        panel.Children.Add(progressBar);
        var cancel = Button("Запросить остановку", () =>
        {
            cancellation.Cancel();
            message.Text = "Остановка запрошена; ждём безопасного завершения.";
        });
        if (cancelable) panel.Children.Add(cancel);
        var dialog = new Window
        {
            Owner = this, Title = title, Width = 480, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Content = panel, Background = (System.Windows.Media.Brush)FindResource("Smoke"),
            Foreground = (System.Windows.Media.Brush)FindResource("Ink"), ShowInTaskbar = false
        };
        bool finished = false;
        dialog.Closing += (_, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            if (cancelable) cancellation.Cancel();
        };
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                var value = await Task.Run(() => work(cancellation.Token));
                show(value);
            }
            catch (OperationCanceledException) { result.Text = "Остановка операции запрошена. Перед продолжением проверьте состояние/журнал."; }
            catch (Exception ex) { result.Text = "Операция не подтверждена: " + ex.Message; }
            finally { finished = true; dialog.Close(); }
        };
        dialog.ShowDialog();
    }

    private void DazipCachePanel(Preparation prep, string id)
    {
        var profile = DazipProfiles.All.Single(p => p.Id == id);
        Page.Children.Add(Text("Проверка локального пакета · " + profile.Title, "Subheading"));
        Page.Children.Add(Text("Нужен собственный исходный архив: " + profile.ArchiveName
            + ". Распакуйте его самостоятельно в отдельную папку, не в игру; выберите плоскую папку с ожидаемыми DAZIP. Мастер сверяет точный архив и ожидаемые DAZIP. Совпадение хешей подтверждает только идентичность известному набору, не подлинность издателя или право на использование."));
        var archive = WizardSourceField(Page, "Исходный архив DAZIP", false);
        var extracted = WizardSourceField(Page, "Распакованная папка с DAZIP", true);
        var status = Text("Проверка ещё не выполнена.");
        var plan = new StackPanel();
        var service = new DazipCacheService(prep);
        void Clear() { plan.Children.Clear(); status.Text = "Выбор изменён. Нужна новая проверка."; }
        archive.TextChanged += (_, _) => Clear();
        extracted.TextChanged += (_, _) => Clear();
        Page.Children.Add(Button("Проверить DAZIP без записи", () =>
        {
            Clear();
            var a = archive.Text; var f = extracted.Text;
            WizardOperation("Проверка DAZIP", _ => service.Preview(id, a, f), preview =>
            {
                status.Text = preview.Message;
                plan.Children.Clear();
                if (preview.State is not (DazipCacheState.Ready or DazipCacheState.AlreadyCached) || preview.Target == null) return;
                plan.Children.Add(Text("Только локальный кэш DAO Guide: " + preview.Target));
                plan.Children.Add(Text("Ожидаемые файлы: " + profile.Files.Count + ". Установка в игру этим шагом не выполняется."));
                foreach (var item in profile.Files) plan.Children.Add(Text(item.Name + " · " + item.Bytes + " байт"));
                if (preview.State == DazipCacheState.AlreadyCached) return;
                plan.Children.Add(Button("Сохранить проверенные DAZIP в локальный кэш", () =>
                {
                    if (!Confirm("Скопировать только проверенные DAZIP в локальный кэш?", preview.Target, "Игра и документы не меняются. DAUpdater не запускается.")) return;
                    plan.Children.Clear();
                    WizardOperation("Подготовка локальных DAZIP", _ => service.Cache(id, a, f, true), outcome =>
                    {
                        status.Text = outcome.Message;
                        if (outcome.State is DazipCacheState.Cached or DazipCacheState.AlreadyCached)
                            plan.Children.Add(Text("Папка подготовленных DAZIP: " + outcome.Target
                                + ". Откройте её самостоятельно в DAUpdater и выберите нужные файлы. Кэш не означает установку."));
                    }, status, false);
                }));
            }, status, false);
        }));
        Page.Children.Add(status);
        Page.Children.Add(plan);
    }


    private void BaseRuPanel(Preparation prep)
    {
        Page.Children.Add(Text("Русский язык · изученный локальный образец", "Subheading"));
        Page.Children.Add(Text("Используется только совпадающий с изученным набором оригинальный локальный архив и его распакованная папка. Файлы издателя не встроены. Хеши идентифицируют изученный пользователем образец; подлинность издателя, происхождение и права на распространение не подтверждены. Используйте только свой законно полученный локальный источник. Точный архив и все 3295 исходных файлов проверяются по SHA-256, включая 5 документов (они не устанавливаются). Выберите папку распаковки с addins, modules, packages, docs. Именованные потоки в распакованных файлах блокируются; стандартный Mark-of-the-Web исходного архива не удаляется. Существующие отличающиеся файлы не перезаписываются. Выберите нужные категории; не отмечайте лишнее."));
        var archive = WizardSourceField(Page, "Исходный RAR русского языка", false);
        var folder = WizardSourceField(Page, "Распакованная папка русского языка", true);
        var text = new CheckBox { Content = "Текст", IsChecked = true };
        var voice = new CheckBox { Content = "Озвучка", IsChecked = true };
        var video = new CheckBox { Content = "Локализованные ролики/сцены", IsChecked = true };
        Page.Children.Add(text); Page.Children.Add(voice); Page.Children.Add(video);
        var status = Text("План ещё не построен.");
        var planPanel = new StackPanel();
        var engine = new BaseRuTransaction(prep);
        var transaction = new ComboBox { IsEditable = true, FontSize = 16, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 6) };
        void Clear() { planPanel.Children.Clear(); status.Text = "Выбор изменён. Нужен новый план."; }
        archive.TextChanged += (_, _) => Clear(); folder.TextChanged += (_, _) => Clear();
        foreach (var check in new[] { text, voice, video }) { check.Checked += (_, _) => Clear(); check.Unchecked += (_, _) => Clear(); }
        Page.Children.Add(Button("Проверить русский пакет и построить план", () =>
        {
            Clear();
            var a = archive.Text; var f = folder.Text;
            var selection = new BaseRuSelection(text.IsChecked == true, voice.IsChecked == true, video.IsChecked == true);
            WizardOperation("Проверка русского пакета", token => engine.Preview(a, f, selection, token), preview =>
            {
                status.Text = preview.Message;
                planPanel.Children.Add(Text($"Новых файлов: {preview.NewFiles}; совпадающих: {preview.IdenticalFiles}; новых байтов: {preview.NewBytes}."));
                planPanel.Children.Add(Text("Отдельных операций: " + preview.Operations + ". План привязан к текущим путям и состоянию назначения."));
                if (preview.State != PackageResult.Prepared) return;
                var lawful = new CheckBox { Content = Text("Подтверждаю, что имею законное право использовать выбранный локальный пакет."), IsChecked = false };
                planPanel.Children.Add(lawful);
                var apply = Button("Применить только этот проверенный план", () =>
                {
                    if (lawful.IsChecked != true) return;
                    if (!Confirm("Установить только выбранные локальные файлы?", prep.Game,
                        $"Новых файлов: {preview.NewFiles}; совпадающих: {preview.IdenticalFiles}; новых байтов: {preview.NewBytes}. Отличающиеся файлы не заменяются. Игра должна быть закрыта.")) return;
                    planPanel.Children.Clear();
                    WizardOperation("Подготовка и установка русского пакета",
                        token => engine.Apply(a, f, selection, token, preview), ShowOutcome, status, true);
                });
                apply.IsEnabled = false;
                lawful.Checked += (_, _) => apply.IsEnabled = true;
                lawful.Unchecked += (_, _) => apply.IsEnabled = false;
                planPanel.Children.Add(apply);
            }, status, true);
        }));
        Page.Children.Add(status); Page.Children.Add(planPanel);
        Page.Children.Add(Text("Журнал установки русского пакета", "Subheading"));
        System.Windows.Automation.AutomationProperties.SetName(transaction, "ID транзакции русского пакета");
        TryStep(() => transaction.ItemsSource = engine.ListTransactions(), status);
        Page.Children.Add(transaction);
        void ShowOutcome(BaseRuOutcome outcome)
        {
            status.Text = $"{LocalState(outcome.State)}: {outcome.Message}\nID: {outcome.Id}\nОжидает: {outcome.Pending}; зафиксировано: {outcome.Committed}; откатано: {outcome.RolledBack}.";
            if (!string.IsNullOrEmpty(outcome.Id)) transaction.Text = outcome.Id;
            TryStep(() => transaction.ItemsSource = engine.ListTransactions(), status);
        }
        Page.Children.Add(Button("Проверить запись журнала", () =>
        {
            string key = transaction.Text;
            WizardOperation("Проверка журнала", _ => engine.Inspect(key), ShowOutcome, status, false);
        }));
        Page.Children.Add(Button("Продолжить прерванную транзакцию", () =>
        {
            string key = transaction.Text;
            if (!Confirm("Продолжить только выбранную транзакцию?", prep.Game, key)) return;
            WizardOperation("Восстановление операции", _ => engine.Resume(key), ShowOutcome, status, false);
        }));
        Page.Children.Add(Button("Откатить выбранную транзакцию", () =>
        {
            string key = transaction.Text;
            if (!Confirm("Откатить только проверенные установленные файлы?", prep.Game, key + "\nИзменённые и конфликтующие файлы не удаляются.")) return;
            WizardOperation("Откат русского пакета", _ => engine.Rollback(key), ShowOutcome, status, false);
        }));
    }

    private static string LocalState(PackageResult result) => result switch
    {
        PackageResult.Blocked => "остановлено",
        PackageResult.NoChanges => "без изменений",
        PackageResult.Prepared => "подготовлено",
        PackageResult.Committed => "зафиксировано",
        PackageResult.RolledBack => "откат выполнен",
        _ => "требуется проверка восстановления"
    };

    // The usual Preparation validation intentionally refuses a missing game executable.
    // If an interrupted LAA operation caused that absence, expose only read-only verification
    // and a separately confirmed, authenticated recovery. Never launch anything from this mode.
    private bool TryMissingLaaRecovery(SetupWizard state, string store)
    {
        if (state.CompletionAt(0) != WizardCompletion.Manual || string.IsNullOrEmpty(state.Game)
            || string.IsNullOrEmpty(state.Documents)) return false;
        Preparation recoveryPrep;
        IReadOnlyList<LaaRecovery> reports;
        LaaPatch patch;
        try
        {
            string target = Preparation.SafePath(Path.Combine(state.Game, @"bin_ship\DAOrigins.exe"));
            if (File.Exists(target)) return false;
            recoveryPrep = Preparation.ForLaaRecovery(state.Game, state.Documents, store);
            patch = new LaaPatch(recoveryPrep);
            reports = patch.List();
            if (reports.Count == 0) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException)
        { return false; }

        Page.Children.Add(Text("Восстановление 4GB · исполняемый файл отсутствует", "Heading"));
        Page.Children.Add(Text("Не запускайте игру и не устанавливайте другие компоненты. Если операция была прервана, сначала восстановите оригинальный DAOrigins.exe. Здесь доступны только чтение журнала и отдельно подтверждённое безопасное восстановление. Неоднозначные записи требуют ручной проверки, без автоматических перемещений."));
        var status = Text("Свежая проверка журнала выполнена без записи.");
        var details = new StackPanel();
        foreach (var report in reports)
        {
            Page.Children.Add(Text((string.IsNullOrEmpty(report.Id) ? "Журнал" : report.Id) + " · " + LocalState(report.State)));
            if (string.IsNullOrEmpty(report.Id)) { Page.Children.Add(Text(report.Message)); continue; }
            var key = report.Id;
            Page.Children.Add(Button("Проверить запись " + key, () =>
            {
                details.Children.Clear();
                WizardOperation("Проверка прерванной LAA", _ => patch.Inspect(key), verified =>
                {
                    details.Children.Add(Text(LocalState(verified.State) + ": " + verified.Message));
                    if (!string.IsNullOrEmpty(verified.BackupPath))
                        details.Children.Add(Text("Резервная копия: " + verified.BackupPath));
                    if (!verified.CanRollback) return;
                    details.Children.Add(Button("Восстановить оригинал 4GB", () =>
                    {
                        if (!Confirm("Восстановить только проверенный оригинальный DAOrigins.exe?", recoveryPrep.Game,
                            key + "\nИгра должна быть закрыта. Никаких других файлов не изменяем.")) return;
                        details.Children.Clear();
                        WizardOperation("Восстановление оригинала LAA", _ => patch.Rollback(key), outcome =>
                        {
                            status.Text = LocalState(outcome.State) + ": " + outcome.Message;
                            if (outcome.State == PackageResult.RolledBack)
                            {
                                advancedPreparation = false;
                                Dispatcher.BeginInvoke(new Action(() => { Render(); Status.Text = outcome.Message; }));
                            }
                        }, status, false);
                    }));
                }, status, false);
            }));
        }
        Page.Children.Add(status);
        Page.Children.Add(details);
        Page.Children.Add(Button("Повторить чтение журнала", Render, "Link"));
        return true;
    }

    private void LaaPanel(Preparation prep)
    {
        Page.Children.Add(Text("4GB / Large Address Aware", "Subheading"));
        Page.Children.Add(Text("Устанавливается только флаг LAA в заголовке совместимого локального DAOrigins.exe. Это не подмена игры, не изменение DRM и не обещание устранить все сбои. Подписанные/неподдерживаемые файлы и неопределённые подписи блокируются. Если флаг уже есть, ничего не нужно менять."));
        Page.Children.Add(Button("Официальная справка NTCore ↗", () => External("https://ntcore.com/software/4gb-patch/"), "Link"));
        var patch = new LaaPatch(prep);
        var status = Text("План 4GB ещё не проверен.");
        var planPanel = new StackPanel();
        var history = new StackPanel();
        var recovery = new StackPanel();
        var id = new TextBox { FontSize = 16, Padding = new Thickness(8),
            Background = (System.Windows.Media.Brush)FindResource("Slate"), Foreground = (System.Windows.Media.Brush)FindResource("Ink") };
        System.Windows.Automation.AutomationProperties.SetName(id, "ID транзакции 4GB");
        id.TextChanged += (_, _) => recovery.Children.Clear();
        void ShowOutcome(PackageOutcome outcome)
        {
            status.Text = LocalState(outcome.State) + ": " + outcome.Message + "\nID: " + outcome.Id;
            recovery.Children.Clear(); history.Children.Clear();
            if (outcome.Id != null) id.Text = outcome.Id;
        }
        Page.Children.Add(Button("Проверить флаг и план 4GB", () =>
        {
            planPanel.Children.Clear();
            WizardOperation("Проверка 4GB", _ => patch.Preview(), plan =>
            {
                string summary = $"Путь: {plan.Path}\nРазмер: {plan.Bytes}\nSHA-256 до: {plan.OriginalSha256}\nSHA-256 после: {plan.PatchedSha256}";
                status.Text = plan.AlreadyEnabled ? "Флаг LAA уже включён. Изменения не нужны." : summary;
                if (plan.AlreadyEnabled) return;
                planPanel.Children.Add(Button("Применить только флаг LAA", () =>
                {
                    if (!Confirm("Установить флаг LAA с резервной копией?", plan.Path, summary)) return;
                    planPanel.Children.Clear();
                    WizardOperation("Установка LAA", _ => patch.Apply(plan), ShowOutcome, status, false);
                }));
            }, status, false);
        }));
        Page.Children.Add(status);
        Page.Children.Add(planPanel);
        Page.Children.Add(Text("Журнал и восстановление 4GB", "Subheading"));
        Page.Children.Add(Button("Показать транзакции 4GB", () =>
        {
            history.Children.Clear(); recovery.Children.Clear();
            WizardOperation("Чтение журнала 4GB", _ => patch.List(), items =>
            {
                if (items.Count == 0) history.Children.Add(Text("Записей для выбранной игры нет."));
                foreach (var item in items)
                    history.Children.Add(Button(item.Id + " · " + LocalState(item.State), () => id.Text = item.Id, "Link"));
            }, status, false);
        }));
        Page.Children.Add(history); Page.Children.Add(Text("ID транзакции 4GB")); Page.Children.Add(id);
        Page.Children.Add(Button("Проверить восстановление 4GB", () =>
        {
            string key = id.Text;
            recovery.Children.Clear();
            WizardOperation("Проверка восстановления 4GB", _ => patch.Inspect(key), outcome =>
            {
                recovery.Children.Add(Text(LocalState(outcome.State) + ": " + outcome.Message));
                if (!string.IsNullOrEmpty(outcome.BackupPath)) recovery.Children.Add(Text("Резервная копия: " + outcome.BackupPath));
                if (!outcome.CanRollback) return;
                recovery.Children.Add(Button("Откатить проверенную транзакцию 4GB", () =>
                {
                    if (!Confirm("Восстановить проверенную резервную копию DAOrigins.exe?", prep.Game, key)) return;
                    WizardOperation("Откат LAA", _ => patch.Rollback(key), ShowOutcome, status, false);
                }));
            }, status, false);
        }));
        Page.Children.Add(recovery);
    }
}