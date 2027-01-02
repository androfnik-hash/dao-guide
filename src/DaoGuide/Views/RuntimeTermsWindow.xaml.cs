using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace DaoGuide;

public partial class RuntimeTermsWindow : Window
{
    private readonly string localAppData;

    public RuntimeTermsWindow(string localAppData)
    {
        InitializeComponent();
        this.localAppData = localAppData;
        using var stream = typeof(RuntimeTermsWindow).Assembly.GetManifestResourceStream("DaoGuide.RuntimeTerms.txt")
            ?? throw new IOException("Missing embedded runtime terms.");
        using var reader = new StreamReader(stream);
        TermsText.Text = reader.ReadToEnd();
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Consent.IsChecked != true) return;
        if (!RuntimeTermsAcceptance.Record(localAppData, true))
        {
            MessageBox.Show(this, "Не удалось сохранить согласие. Проверьте доступность локальной папки приложения. Программа не продолжит работу без сохранённого согласия.", "DAO Guide", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private void OpenLink(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url }) return;
        if (url is not ("https://dotnet.microsoft.com/en-us/dotnet_library_license.htm" or
            "https://learn.microsoft.com/en-us/legal/windows-sdk/license" or
            "https://learn.microsoft.com/en-us/legal/windows-sdk/redist" or
            "https://privacy.microsoft.com/privacystatement")) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "Не удалось открыть ссылку. Адрес приведён в тексте условий; откройте его вручную.", "DAO Guide", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
