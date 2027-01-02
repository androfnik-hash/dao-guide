using System.IO;
using System.Windows;

namespace DaoGuide;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Installer-only commands have fixed destinations and no game access or normal app launch.
        if (e.Args.Length > 0)
        {
            if (e.Args is ["--prepare-packages", var source, var ids])
            {
                bool prepared = PreparedPackagesBootstrap.Import(source, AppContext.BaseDirectory, ids);
                if (!prepared && PreparedPackagesBootstrap.LastIncompleteStage is string retained)
                {
                    MessageBox.Show("Не удалось подтвердить или безопасно очистить неполный набор. Он сохранён для проверки:\n" + retained +
                        "\nИгра не изменена. Остальные готовые наборы можно использовать.", "DAO Guide", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Shutdown(2);
                    return;
                }
                Shutdown(prepared ? 0 : 1);
                return;
            }
            if (e.Args is ["--create-app-shortcut"])
            {
                var shortcut = DesktopShortcut.CreateApp(AppContext.BaseDirectory);
                if (!shortcut.Success) MessageBox.Show(shortcut.Message, "DAO Guide", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(shortcut.Success ? 0 : 1);
                return;
            }
            if (e.Args is ["--remove-app-shortcut"])
            {
                DesktopShortcut.RemoveApp(AppContext.BaseDirectory);
                Shutdown();
                return;
            }
        }
        string localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!RuntimeTermsAcceptance.IsAccepted(localAppData))
        {
            try
            {
                if (new RuntimeTermsWindow(localAppData).ShowDialog() != true)
                {
                    Shutdown();
                    return;
                }
            }
            catch (IOException)
            {
                MessageBox.Show("Не удалось открыть условия компонентов Microsoft. Программа закрывается.", "DAO Guide",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }
        }

        MainWindow = new MainWindow();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow.Show();
    }
}
