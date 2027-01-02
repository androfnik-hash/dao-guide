using System.IO;
using System.Security;

namespace DaoGuide;

internal static class RuntimeTermsAcceptance
{
    // Bump when the applicable runtime terms or the acceptance notice changes.
    private const string Version = "0.2.1-runtime-terms-1";
    private const string Marker = "runtime-terms.txt";

    private static string DirectoryPath(string localAppData) =>
        Path.Combine(Path.GetFullPath(localAppData), "DaoGuide");

    private static bool IsReparse(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    internal static bool IsAccepted(string localAppData)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(localAppData)) return false;
            string directory = DirectoryPath(localAppData);
            string marker = Path.Combine(directory, Marker);
            return Directory.Exists(directory) && !IsReparse(directory) &&
                File.Exists(marker) && !IsReparse(marker) && new FileInfo(marker).Length <= 128 &&
                File.ReadAllText(marker) == Version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or SecurityException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool Record(string localAppData, bool explicitlyAccepted)
    {
        if (!explicitlyAccepted || string.IsNullOrWhiteSpace(localAppData)) return false;
        string? temporary = null;
        try
        {
            if (IsAccepted(localAppData)) return true;
            string directory = DirectoryPath(localAppData);
            Directory.CreateDirectory(directory);
            if (IsReparse(directory)) return false;
            string marker = Path.Combine(directory, Marker);
            if (Directory.Exists(marker) || (File.Exists(marker) && IsReparse(marker))) return false;
            temporary = Path.Combine(directory, Marker + "." + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(Version));
                stream.Flush(true);
            }
            File.Move(temporary, marker, overwrite: true);
            return IsAccepted(localAppData);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or SecurityException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (temporary != null)
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
