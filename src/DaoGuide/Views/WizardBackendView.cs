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

}
