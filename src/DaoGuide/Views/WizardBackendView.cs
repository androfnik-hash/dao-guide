using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace DaoGuide;

public partial class MainWindow
{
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
        bool finished = false, succeeded = false;
        T? completed = default;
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
                completed = value; succeeded = true;
            }
            catch (OperationCanceledException) { result.Text = "Остановка операции запрошена. Перед продолжением проверьте состояние/журнал."; }
            catch (Exception ex) { result.Text = "Операция не подтверждена: " + ex.Message; }
            finally { finished = true; dialog.Close(); }
        };
        dialog.ShowDialog();
        if (succeeded) try { show(completed!); } catch (Exception ex) { result.Text = "Требуется действие: " + ex.Message; }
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

    private void LaaRecoveryPanel(Preparation prep, Panel panel)
    {
        var patch = new LaaPatch(prep);
        var status = Text("");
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
        panel.Children.Add(Text("Журнал и восстановление 4GB", "Subheading"));
        panel.Children.Add(Button("Показать транзакции 4GB", () =>
        {
            history.Children.Clear(); recovery.Children.Clear();
            WizardOperation("Чтение журнала 4GB", _ => patch.List(), items =>
            {
                if (items.Count == 0) history.Children.Add(Text("Записей для выбранной игры нет."));
                foreach (var item in items)
                    history.Children.Add(Button(item.Id + " · " + LocalState(item.State), () => id.Text = item.Id, "Link"));
            }, status, false);
        }));
        panel.Children.Add(history); panel.Children.Add(Text("ID транзакции 4GB")); panel.Children.Add(id);
        panel.Children.Add(Button("Проверить восстановление 4GB", () =>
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
        panel.Children.Add(recovery); panel.Children.Add(status);
    }
}