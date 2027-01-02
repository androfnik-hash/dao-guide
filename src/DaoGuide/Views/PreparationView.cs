using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;

namespace DaoGuide;

public partial class MainWindow
{
    private string gamePath = "";
    private string documentsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "BioWare", "Dragon Age");

    private void ShowAdvancedPreparation()
    {
        Page.Children.Add(Text("1. Выберите папки", "Subheading"));
        var result = new StackPanel();
        var catalogPanel = new StackPanel();
        ShowComponentCatalog(catalogPanel, ComponentCatalog.Unchecked());
        var game = FolderField("Папка игры", gamePath);
        var documents = FolderField("Папка BioWare\\Dragon Age", documentsPath);
        var notice = Text("Проверка читает только выбранные папки. Изменения требуют отдельного подтверждения.");
        notice.Margin = new Thickness(0, 10, 0, 10);
        Page.Children.Add(notice);

        void Clear()
        {
            gamePath = game.Text;
            documentsPath = documents.Text;
            result.Children.Clear();
            ShowComponentCatalog(catalogPanel, ComponentCatalog.Unchecked());
            notice.Text = "Проверьте выбранные папки. Настройки игры пока не менялись.";
        }
        game.TextChanged += (_, _) => Clear();
        documents.TextChanged += (_, _) => Clear();

        Page.Children.Add(Button("Найти в библиотеках Steam", () => TryStep(() =>
        {
            string? steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (string.IsNullOrWhiteSpace(steam)) throw new IOException("Steam не найден. Укажите папку игры вручную.");
            var games = Preparation.FindGames(steam);
            result.Children.Clear();
            if (games.Count == 1) game.Text = games[0];
            foreach (var item in games) result.Children.Add(Button(item, () => game.Text = item, "Link"));
            notice.Text = games.Count == 0 ? "Ultimate Edition не найдена. Укажите папку вручную." :
                "Найдены установки Steam. Выберите нужную и нажмите «Проверить установку».";
        }, notice)));

        void Scan()
        {
            result.Children.Clear();
            ShowComponentCatalog(catalogPanel, ComponentCatalog.Unchecked());
            TryStep(() =>
            {
                var prep = new Preparation(game.Text, documents.Text, Path.GetDirectoryName(path)!);
                ShowComponentCatalog(catalogPanel, prep.ComponentCatalog());
                var checks = prep.Diagnostics();
                notice.Text = "Проверка завершена. Наличие файлов не подтверждает работоспособность или лицензию.";
                result.Children.Add(Text("2. Результаты проверки", "Subheading"));
                result.Children.Add(Text(string.Join("\n", checks)));
                MultiInstallPanel(prep, result);
                ArchivePreviewPanel(prep, result);
                if (File.Exists(prep.Ini)) SettingsPlan(prep, result, Scan);
                result.Children.Add(Text("Утилиты игры · ручной шаг", "Subheading"));
                result.Children.Add(Text("Проверьте целостность игры через Steam. Для отсутствующих DLC проверьте утилиты redist. DAUpdater открывает выбранные вами легальные DAZIP. Мастер показывает файлы, запуск остаётся за вами."));
                foreach (var tool in Preparation.Tools)
                {
                    if (File.Exists(prep.ToolPath(tool)))
                        result.Children.Add(Button("Показать " + Path.GetFileName(tool), () => TryStep(() =>
                        {
                            var file = prep.ToolPath(tool);
                            if (!File.Exists(file)) throw new IOException("Файл больше не найден.");
                            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                                "/select,\"" + file + "\"") { UseShellExecute = false });
                        }, notice), "Link"));
                }
            }, notice);
        }
        var scan = Button("Проверить установку", Scan);
        scan.Margin = new Thickness(0, 8, 0, 0);
        scan.SetResourceReference(BackgroundProperty, "Wine");
        Page.Children.Add(scan);
        Page.Children.Add(result);
        Page.Children.Add(catalogPanel);
    }

    private void ShowComponentCatalog(StackPanel panel, IReadOnlyList<ComponentCheck> components)
    {
        panel.Children.Clear();
        panel.Children.Add(Text("Каталог компонентов подготовки", "Subheading"));
        panel.Children.Add(Text("Каталог справочный. Версии указаны по источникам, не по установленным файлам. Мастер ничего не загружает и не устанавливает. Обнаруженный признак не подтверждает работоспособность или лицензию."));
        foreach (var item in components)
        {
            var c = item.Component;
            var status = item.Status switch
            {
                ComponentStatus.Detected => "Обнаружен признак",
                ComponentStatus.Absent => "Признак не найден",
                _ => "Не подтверждено"
            };
            panel.Children.Add(Text(c.Title + " · " + status, "Subheading"));
            panel.Children.Add(Text("Автор: " + c.Author + "\nВерсия: " + c.Version + "\n" + item.Evidence + "\n" + c.Note + "\n" + c.Rights));
            panel.Children.Add(Button("Источник ↗", () => External(c.SourceUrl), "Link"));
        }
    }


    private TextBox FolderField(string label, string value)
    {
        Page.Children.Add(Text(label, "Subheading"));
        var row = new DockPanel();
        var input = new TextBox
        {
            Text = value, FontSize = 16, Padding = new Thickness(8), VerticalContentAlignment = VerticalAlignment.Center,
            Background = (Brush)FindResource("Slate"), Foreground = (Brush)FindResource("Ink"),
            CaretBrush = (Brush)FindResource("Ink"), BorderBrush = (Brush)FindResource("Bronze")
        };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        var browse = Button("Выбрать", () =>
        {
            var dialog = new OpenFolderDialog { Title = label };
            if (dialog.ShowDialog(this) == true) input.Text = dialog.FolderName;
        });
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(input);
        Page.Children.Add(row);
        return input;
    }

    private void SettingsPlan(Preparation prep, StackPanel result, Action refresh)
    {
        result.Children.Add(Text("3. План изменений", "Subheading"));
        result.Children.Add(Text(prep.Ini));
        result.Children.Add(Text("Выбирайте только установленные языки. Мастер меняет параметры, а файлы перевода устанавливаются отдельно. Закройте игру и её настройки до применения."));
        var preview = new StackPanel();
        ComboBox Choice(string label, params string[] options)
        {
            var combo = new ComboBox { FontSize = 16, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 6),
                Foreground = SystemColors.ControlTextBrush, ItemTemplate = (DataTemplate)FindResource("ChoiceText") };
            System.Windows.Automation.AutomationProperties.SetName(combo, label + " · выбор");
            combo.Items.Add("Оставить как есть");
            foreach (var option in options) combo.Items.Add(option);
            combo.SelectedIndex = 0;
            combo.SelectionChanged += (_, _) => preview.Children.Clear();
            result.Children.Add(Text(label));
            result.Children.Add(combo);
            return combo;
        }
        var language = Choice("Текст · Locale", "Русский (ru-ru)", "Английский (en-us)");
        var voice = Choice("Озвучка · VOLanguage", "Русская (ru-ru)", "Английская (en-us)");
        var videos = Choice("Вступительные ролики", "Пропускать", "Показывать");
        string? Code(ComboBox box) => box.SelectedIndex switch { 1 => "ru-ru", 2 => "en-us", _ => null };
        var message = Text("");
        result.Children.Add(Button("Показать план без изменений", () =>
        {
            preview.Children.Clear();
            TryStep(() =>
            {
                var plan = prep.Plan(Code(language), Code(voice), videos.SelectedIndex == 0 ? null : videos.SelectedIndex == 1);
                message.Text = plan.Changes.Count == 0 ? "Изменений нет." : "План готов. Файл ещё не изменён.";
                if (plan.Changes.Count == 0) return;
                var summary = string.Join("\n", plan.Changes);
                preview.Children.Add(Text(summary, "Subheading"));
                preview.Children.Add(Text("Перед записью будет создана копия INI с проверкой SHA-256. Без нужных языковых файлов игра может работать некорректно."));
                preview.Children.Add(Button("Применить изменения INI", () => TryStep(() =>
                {
                    if (!Confirm("Изменить только эти параметры?", prep.Ini, summary)) return;
                    prep.Apply(plan);
                    refresh();
                    Status.Text = "INI записан и проверен. Резервная копия сохранена.";
                }, message)));
            }, message);
        }));
        result.Children.Add(message);
        result.Children.Add(preview);
        var backup = prep.Latest();
        if (backup == null) return;
        result.Children.Add(Text("Последняя резервная копия", "Subheading"));
        result.Children.Add(Text(string.Join("\n", backup.Changes)));
        result.Children.Add(Button("Откатить изменения INI", () => TryStep(() =>
        {
            if (!Confirm("Вернуть предыдущий INI?", prep.Ini, string.Join("\n", backup.Changes))) return;
            prep.Rollback(backup);
            refresh();
            Status.Text = "Исходный INI восстановлен и проверен.";
        }, message)));
    }

    private bool Confirm(string question, string file, string changes) =>
        MessageBox.Show(this, question + "\n\n" + file + "\n\n" + changes, "DAO Guide",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private static void TryStep(Action action, TextBlock message)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or XmlException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            message.Text = "Остановлено. " + ex.Message;
        }
    }
}
