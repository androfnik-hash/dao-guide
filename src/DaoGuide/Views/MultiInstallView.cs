using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DaoGuide;

public partial class MainWindow
{
    private void MultiInstallPanel(Preparation prep, StackPanel result)
    {
        var panel = new StackPanel();
        result.Children.Add(panel);
        panel.Children.Add(Text("Установка Patch FixMultiDAO 1.06b", "Subheading"));
        panel.Children.Add(Text("Поддержан конкретный оригинальный RAR Nexus. Скачайте его самостоятельно и распакуйте вне игры и документов. Выберите оригинальный RAR и внутреннюю папку PatchFixMultiDAO. Мастер проверяет SHA-256 RAR, все четыре оригинальных ERF и их размеры/хеши. Файлы модификации в программу не включены."));
        panel.Children.Add(Button("Официальный файл на Nexus ↗", () => External(MultiProfile.Source), "Link"));
        panel.Children.Add(Text("По автору: DAO 1.05, любой язык, рекомендуется новая игра. Установятся base.erf, module_1.erf (исчезновение трупов), module_2.erf (восстановление ранее недоступных уникальных предметов). Необязательный module_3.erf (баланс стрел и болтов) не устанавливается. FixRuDAO не совмещать с MultiDAO. Совместимость с прочими модами и сохранениями не гарантируется."));
        panel.Children.Add(Text("Закройте игру. Папка packages\\core\\override в выбранных документах должна уже существовать: мастер не создаёт её автоматически. Существующую неполную или изменённую папку он не перезаписывает."));

        TextBox Field(string label, bool directory)
        {
            panel.Children.Add(Text(label));
            var row = new DockPanel();
            var input = new TextBox
            {
                FontSize = 16, Padding = new Thickness(8),
                Background = (Brush)FindResource("Slate"), Foreground = (Brush)FindResource("Ink"),
                CaretBrush = (Brush)FindResource("Ink"), BorderBrush = (Brush)FindResource("Bronze")
            };
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            var choose = Button(directory ? "Выбрать папку" : "Выбрать RAR", () =>
            {
                if (directory)
                {
                    var dialog = new OpenFolderDialog { Title = label };
                    if (dialog.ShowDialog(this) == true) input.Text = dialog.FolderName;
                }
                else
                {
                    var dialog = new OpenFileDialog { Filter = "RAR (*.rar)|*.rar", CheckFileExists = true, Multiselect = false };
                    if (dialog.ShowDialog(this) == true) input.Text = dialog.FileName;
                }
            });
            DockPanel.SetDock(choose, Dock.Right);
            row.Children.Add(choose);
            row.Children.Add(input);
            panel.Children.Add(row);
            return input;
        }

        var rar = Field("Оригинальный RAR MultiDAO", false);
        var extracted = Field("Распакованная папка PatchFixMultiDAO", true);
        var status = Text("План не построен.");
        var planPanel = new StackPanel();
        TextBox id = new()
        {
            FontSize = 16, Padding = new Thickness(8),
            Background = (Brush)FindResource("Slate"), Foreground = (Brush)FindResource("Ink"),
            CaretBrush = (Brush)FindResource("Ink"), BorderBrush = (Brush)FindResource("Bronze")
        };
        System.Windows.Automation.AutomationProperties.SetName(id, "ID транзакции MultiDAO");
        var engine = new PackageTransaction(prep);
        var confirmation = new StackPanel();
        void Ask(string title, string details, string confirmLabel, Action approved)
        {
            confirmation.Children.Clear();
            confirmation.Children.Add(Text(title, "Subheading"));
            confirmation.Children.Add(Text(details));
            var yes = Button(confirmLabel, () => { confirmation.Children.Clear(); approved(); });
            yes.SetResourceReference(BackgroundProperty, "Wine");
            confirmation.Children.Add(yes);
            confirmation.Children.Add(Button("Отмена MultiDAO", () =>
            {
                confirmation.Children.Clear();
                status.Text = "Отменено. Файлы не изменены.";
            }));
            _ = confirmation.Dispatcher.BeginInvoke(new Action(() => confirmation.BringIntoView()));
        }


        void Reset()
        {
            planPanel.Children.Clear();
            confirmation.Children.Clear();
            status.Text = "План не построен.";
        }

        rar.TextChanged += (_, _) => Reset();
        extracted.TextChanged += (_, _) => Reset();
        id.TextChanged += (_, _) => confirmation.Children.Clear();
        async Task RunOutcome(Func<PackageOutcome> action, string during)
        {
            panel.IsEnabled = false;
            planPanel.Children.Clear();
            confirmation.Children.Clear();
            status.Text = during;
            try
            {
                var outcome = await Task.Run(action);
                if (outcome.Id != null && Guid.TryParseExact(outcome.Id, "N", out _))
                    id.Text = outcome.Id;
                string state = outcome.State switch
                {
                    PackageResult.Committed => "Установлено",
                    PackageResult.RolledBack => "Перемещено в карантин",
                    PackageResult.NeedsRecovery => "Требуется восстановление",
                    PackageResult.NoChanges => "Изменений нет",
                    _ => "Остановлено"
                };
                status.Text = state + ". " + outcome.Message + (outcome.Id == null ? "" : "\nID: " + outcome.Id);
                Status.Text = state + ". " + outcome.Message;
            }
            finally { panel.IsEnabled = true; }
        }

        panel.Children.Add(Button("Проверить оригинал и построить план MultiDAO", async () =>
        {
            panel.IsEnabled = false;
            planPanel.Children.Clear();
            confirmation.Children.Clear();
            status.Text = "Проверяю оригинальный RAR и четыре ERF. Изменений нет.";
            string source = rar.Text, folder = extracted.Text;
            try
            {
                var plan = await Task.Run(() => engine.PreviewFolder(source, folder));
                status.Text = plan.Message;
                if (plan.Target == null) return;
                planPanel.Children.Add(Text("Назначение: " + plan.Target));
                planPanel.Children.Add(Text("SHA-256 оригинального RAR: " + plan.ArchiveSha256));
                foreach (var f in plan.Files)
                    planPanel.Children.Add(Text(f.Name + " · " + f.Bytes + " Б · " + (f.Install ? "установить" : "пропустить (необязательно)") + "\nSHA-256: " + f.Sha256));
                if (plan.State != PackageResult.Prepared) return;
                planPanel.Children.Add(Text("Перед перемещением снова проверяются архив, четыре исходных файла, папки, работа игры и отсутствие конфликтов. Будет записан журнал новой папки; существующие файлы не перезаписываются."));
                var apply = Button("Установить 3 проверенных ERF MultiDAO", () =>
                {
                    Ask("Подтверждение установки MultiDAO",
                        plan.Target + "\nБудут перемещены только base.erf, module_1.erf, module_2.erf в новую папку. module_3.erf не устанавливается. Существующие файлы не перезаписываются.",
                        "Подтвердить установку MultiDAO",
                        async () => await RunOutcome(() => engine.Install(source, "fix-multi", folder), "Проверяю заново и подготавливаю установку."));
                });
                apply.SetResourceReference(BackgroundProperty, "Wine");
                planPanel.Children.Add(apply);
            }
            finally { panel.IsEnabled = true; }
        }));
        panel.Children.Add(status);
        panel.Children.Add(planPanel);
        panel.Children.Add(confirmation);
        panel.Children.Add(Text("Журнал MultiDAO · откат или сверка", "Subheading"));
        panel.Children.Add(Text("Сохраните ID операции. Для отката снова выберите тот же оригинальный RAR и распакованные ERF. Откат возможен только для неизменённой папки, установленной мастером; она перемещается в карантин, а не удаляется."));
        panel.Children.Add(id);
        panel.Children.Add(Button("Откатить транзакцию MultiDAO", () =>
        {
            string source = rar.Text, folder = extracted.Text, tx = id.Text.Trim();
            if (!Guid.TryParseExact(tx, "N", out _)) { status.Text = "Введите ID операции."; return; }
            string destination = Path.Combine(prep.Documents, "packages", "core", "override", MultiProfile.Name);
            Ask("Подтверждение отката MultiDAO",
                destination + "\nID: " + tx + ". Неизменённая папка переместится в карантин, не будет удалена. При изменении файла, ACL, потока или идентичности откат запрещён.",
                "Подтвердить откат MultiDAO",
                async () => await RunOutcome(() => engine.Rollback(source, "fix-multi", tx, folder), "Сверяю журнал и неизменность папки."));
        }));
        panel.Children.Add(Button("Сверить журнал MultiDAO (без переноса файлов)", async () =>
        {
            string source = rar.Text, folder = extracted.Text, tx = id.Text.Trim();
            if (!Guid.TryParseExact(tx, "N", out _)) { status.Text = "Введите ID операции."; return; }
            await RunOutcome(() => engine.Recover(source, "fix-multi", tx, folder), "Сверяю журнал; файлы компонента не перемещаются.");
        }));
    }
}
