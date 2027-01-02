using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DaoGuide;

public partial class MainWindow
{
    private void ArchivePreviewPanel(Preparation prep, StackPanel result)
    {
        var panel = new StackPanel();
        result.Children.Add(panel);
        panel.Children.Add(Text("Предпросмотр локального ZIP", "Subheading"));
        panel.Children.Add(Text("Установка из ZIP недоступна: нет проверенного ZIP-профиля. Для проверенного MultiDAO используйте отдельный мастер RAR/ERF. Предпросмотр ZIP не разрешает запись или откат."));
        panel.Children.Add(Text("Выберите компонент и ZIP, полученный вами из разрешённого источника. Никаких файлов не извлекается. Для реальных пакетов доверенные профили пока не подтверждены: доступен только справочный просмотр содержимого без назначения файлов. После закрытия ZIP может измениться; перед будущей установкой нужна повторная проверка."));
        panel.Children.Add(Text("Допустим ограниченный ZIP: до 64 МиБ, до 1024 записей, до 16 МиБ на файл, без комментария архива, шифрования, потоковых дескрипторов и ссылок. Проверяются безопасные ASCII-имена, ограниченные расширения и известные сигнатуры первых 512 байт. Это не гарантирует отсутствие всех вложенных архивов или исполняемых файлов."));
        string[] ids = ["fix-ru", "fix-multi", "ftg"];
        var choice = new ComboBox
        {
            FontSize = 16, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 6),
            Foreground = SystemColors.ControlTextBrush, ItemTemplate = (DataTemplate)FindResource("ChoiceText")
        };
        System.Windows.Automation.AutomationProperties.SetName(choice, "Компонент ZIP");
        foreach (var id in ids) choice.Items.Add(ComponentCatalog.Items.Single(c => c.Id == id).Title);
        choice.SelectedIndex = 0;
        panel.Children.Add(choice);
        var row = new DockPanel();
        var input = new TextBox
        {
            FontSize = 16, Padding = new Thickness(8),
            Background = (Brush)FindResource("Slate"), Foreground = (Brush)FindResource("Ink"),
            CaretBrush = (Brush)FindResource("Ink"), BorderBrush = (Brush)FindResource("Bronze")
        };
        System.Windows.Automation.AutomationProperties.SetName(input, "Путь к локальному ZIP");
        var browse = Button("Выбрать ZIP", () =>
        {
            var dialog = new OpenFileDialog { Filter = "ZIP (*.zip)|*.zip", CheckFileExists = true, Multiselect = false };
            if (dialog.ShowDialog(this) == true) input.Text = dialog.FileName;
        });
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(input);
        panel.Children.Add(row);
        var status = Text("Архив не проверен.");
        var preview = new StackPanel();
        CancellationTokenSource? active = null;
        void Reset()
        {
            active?.Cancel();
            active = null;
            preview.Children.Clear();
            status.Text = "Архив не проверен.";
        }
        input.TextChanged += (_, _) => Reset();
        choice.SelectionChanged += (_, _) => Reset();
        panel.Unloaded += (_, _) => Reset();

        panel.Children.Add(Button("Проверить ZIP без установки", async () =>
        {
            Reset();
            using var current = new CancellationTokenSource();
            active = current;
            string archive = input.Text;
            string id = ids[choice.SelectedIndex];
            status.Text = "Читаю ZIP. Файлы не изменяются.";
            try
            {
                var report = await Task.Run(() => prep.PreviewArchive(archive, id, current.Token), current.Token);
                if (active != current) return;
                status.Text = report.VerifiedProfile
                    ? "Профиль подтверждён; показан только план чтения."
                    : "Не подтверждено; ручная проверка. Нет доверенного профиля, назначения не определены.";
                preview.Children.Add(Text("SHA-256 ZIP: " + report.ArchiveSha256));
                preview.Children.Add(Text($"Файлов: {report.Entries.Count}. Всего распакованных байт (прочитано потоково): {report.Entries.Sum(e => e.Bytes)}."));
                foreach (var entry in report.Entries)
                {
                    string label = entry.Status switch
                    {
                        ArchiveEntryStatus.New => "новый",
                        ArchiveEntryStatus.Identical => "совпадает",
                        ArchiveEntryStatus.Conflict => "конфликт",
                        ArchiveEntryStatus.Blocked => "заблокировано",
                        _ => "назначение не определено"
                    };
                    preview.Children.Add(Text(entry.Name + " · " + entry.Bytes + " Б · " + label
                        + (entry.Target == null ? "" : "\n" + entry.Target) + "\nSHA-256: " + entry.Sha256));
                }
            }
            catch (OperationCanceledException) { if (active == current) status.Text = "Проверка отменена."; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException)
            {
                if (active == current) status.Text = "ZIP отклонён. " + ex.Message;
            }
            finally { if (active == current) active = null; }
        }));
        panel.Children.Add(Button("Отменить / очистить предпросмотр", Reset));
        panel.Children.Add(status);
        panel.Children.Add(preview);
    }
}
