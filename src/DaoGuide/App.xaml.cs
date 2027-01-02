using System.IO;
using System.Windows;

namespace DaoGuide;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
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
