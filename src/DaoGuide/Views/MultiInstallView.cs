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
        panel.Children.Add(Text("Patch FixMultiDAO 1.06b", "Subheading"));
        panel.Children.Add(Text("Исправления для DAO 1.05. Для новой игры. Не совмещайте с FixRuDAO."));
        panel.Children.Add(Button("Скачать оригинал на Nexus ↗", () => External(MultiProfile.Source), "Link"));
        panel.Children.Add(Text("Скачайте архив, распакуйте вне игры и выберите оба ниже."));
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
        var status = Text("");
        var engine = new PackageTransaction(prep);
        var id = new TextBox { FontSize = 16, Padding = new Thickness(8), Background = (Brush)FindResource("Slate"), Foreground = (Brush)FindResource("Ink") };
        System.Windows.Automation.AutomationProperties.SetName(id, "ID транзакции MultiDAO");
        void Show(PackageOutcome outcome)
        {
            if (outcome.Id != null && Guid.TryParseExact(outcome.Id, "N", out _)) id.Text = outcome.Id;
            status.Text = LocalState(outcome.State) + ": " + outcome.Message;
            if (outcome.State == PackageResult.NeedsRecovery) status.Text += "\nОткройте журнал восстановления ниже. ID: " + outcome.Id;
        }
        panel.Children.Add(Primary("Установить MultiDAO", () =>
        {
            if (prep.IsGameRunning) { status.Text = "Закройте игру и лаунчер."; return; }
            string source = rar.Text, folder = extracted.Text;
            WizardOperation("Проверка MultiDAO", _ => engine.PreviewFolder(source, folder), plan =>
            {
                status.Text = plan.Message;
                if (plan.State != PackageResult.Prepared || plan.Target == null) return;
                if (!Confirm("Установить MultiDAO?", plan.Target, "Будут установлены base.erf, module_1.erf и module_2.erf. Существующие файлы не перезаписываются.")) return;
                WizardOperation("Установка MultiDAO", _ => engine.Install(source, "fix-multi", folder), Show, status, false);
            }, status, false);
        }));
        panel.Children.Add(status);
        var recovery = new Expander { Header = "Журнал и восстановление MultiDAO", Margin = new Thickness(0, 6, 0, 6) };
        var journal = new StackPanel(); recovery.Content = journal; panel.Children.Add(recovery);
        journal.Children.Add(Text("Для сверки/отката выберите те же оригинальный RAR и распакованные файлы, затем укажите ID операции."));
        journal.Children.Add(id);
        journal.Children.Add(Button("Откатить транзакцию", () =>
        {
            string source = rar.Text, folder = extracted.Text, tx = id.Text.Trim();
            if (!Guid.TryParseExact(tx, "N", out _)) { status.Text = "Введите ID операции."; return; }
            string destination = Path.Combine(prep.Documents, "packages", "core", "override", MultiProfile.Name);
            if (Confirm("Откатить MultiDAO?", destination, tx + "\nНеизменённая папка переместится в карантин, не будет удалена."))
                WizardOperation("Откат MultiDAO", _ => engine.Rollback(source, "fix-multi", tx, folder), Show, status, false);
        }));
        journal.Children.Add(Button("Сверить журнал", () =>
        {
            string source = rar.Text, folder = extracted.Text, tx = id.Text.Trim();
            if (!Guid.TryParseExact(tx, "N", out _)) { status.Text = "Введите ID операции."; return; }
            WizardOperation("Сверка журнала", _ => engine.Recover(source, "fix-multi", tx, folder), Show, status, false);
        }));
    }
}