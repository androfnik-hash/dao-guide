using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DaoGuide;

internal sealed record ShortcutOutcome(bool Success, string Message);

// Windows Script Host ShellLink COM API; never runs the target.
// https://learn.microsoft.com/en-us/troubleshoot/windows-client/admin-development/create-desktop-shortcut-with-wsh
[SupportedOSPlatform("windows")]
internal static class DesktopShortcut
{
    private static dynamic Shell() => Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;

    internal static bool Matches(string link, string target, string marker)
    {
        object? shell = null, shortcut = null;
        try
        {
            _ = PackageFileSafety.Evidence(link, false);
            shell = Shell();
            shortcut = ((dynamic)shell).CreateShortcut(link);
            dynamic value = shortcut;
            return string.Equals((string)value.TargetPath, target, StringComparison.OrdinalIgnoreCase)
                && (string)value.Arguments == "" && (string)value.Description == marker
                && string.Equals((string)value.WorkingDirectory, Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase)
                && string.Equals((string)value.IconLocation, target + ",0", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidDataException or ArgumentException) { return false; }
        finally { Release(shortcut); Release(shell); }
    }

    private static void Release(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj);
    }

    internal static ShortcutOutcome Create(string desktop, string name, string target, string marker, LaaPlan? verifiedGame = null)
    {
        object? shell = null, shortcut = null;
        string? staged = null;
        try
        {
            desktop = Preparation.SafePath(desktop);
            target = Preparation.SafePath(target);
            // Retain a non-write/non-delete sharing handle so the verified game target cannot
            // change between LAA validation and publication of its link.
            using var retained = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            var targetIdentity = PackageFileSafety.Evidence(retained.SafeFileHandle, false);
            if (verifiedGame != null && (!verifiedGame.AlreadyEnabled || verifiedGame.FileIdentity != targetIdentity ||
                verifiedGame.Path != target || retained.Length != verifiedGame.Bytes ||
                Convert.ToHexString(SHA256.HashData(retained)) != verifiedGame.PatchedSha256))
                return new(false, "Файл игры изменился после проверки 4GB. Ярлык не создан.");
            using var pins = new PackageFileSafety.ParentPins(desktop, Path.GetDirectoryName(target)!);
            string link = Path.Combine(desktop, name);
            if (File.Exists(link) || Directory.Exists(link))
                return Matches(link, target, marker) ? new(true, "Ярлык уже создан.") : new(false, "Такой ярлык уже существует. Существующий ярлык не изменён.");
            staged = Path.Combine(desktop, ".DaoGuide-" + Guid.NewGuid().ToString("N") + ".lnk");
            shell = Shell();
            shortcut = ((dynamic)shell).CreateShortcut(staged);
            dynamic value = shortcut;
            value.TargetPath = target;
            value.Arguments = "";
            value.WorkingDirectory = Path.GetDirectoryName(target)!;
            value.Description = marker;
            value.IconLocation = target + ",0";
            value.Save();
            if (!Matches(staged, target, marker)) return new(false, "Не удалось проверить ярлык.");
            pins.Verify();
            if (PackageFileSafety.Evidence(retained.SafeFileHandle, false) != targetIdentity ||
                PackageFileSafety.Evidence(target, false) != targetIdentity) return new(false, "Целевой файл изменился. Ярлык не создан.");
            File.Move(staged, link); // Atomic no-overwrite publication; preserves an existing link even if created concurrently.
            staged = null;
            return new(true, "Ярлык создан на рабочем столе.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidDataException or ArgumentException or NotSupportedException)
        { return new(false, "Не удалось создать ярлык. Проверьте доступ к рабочему столу."); }
        finally
        {
            Release(shortcut); Release(shell);
            if (staged != null && File.Exists(staged) && Matches(staged, target, marker))
                try { File.Delete(staged); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref int data, uint length);

    internal static ShortcutOutcome CreateApp(string installDirectory) => Create(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "DAO Guide.lnk", Path.Combine(installDirectory, "DaoGuide.exe"), "DAO Guide: application shortcut");

    internal static void RemoveApp(string installDirectory) => RemoveApp(installDirectory, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

    internal static void RemoveApp(string installDirectory, string desktop)
    {
        try
        {
            desktop = Preparation.SafePath(desktop);
            string target = Preparation.SafePath(Path.Combine(installDirectory, "DaoGuide.exe"));
            string link = Preparation.SafePath(Path.Combine(desktop, "DAO Guide.lnk"));
            using var pins = new PackageFileSafety.ParentPins(desktop);
            if (!File.Exists(link)) return;
            var before = PackageFileSafety.Evidence(link, false);
            if (!Matches(link, target, "DAO Guide: application shortcut")) return;
            pins.Verify();
            // Delete the exact previously inspected object, not whatever later appears at the path.
            using var handle = CreateFile(link, 0x30080, 3, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
            if (!handle.IsInvalid && PackageFileSafety.Evidence(handle, false) == before && PackageFileSafety.Evidence(link, false) == before)
            {
                int delete = 1;
                _ = SetFileInformationByHandle(handle, 4, ref delete, 1);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidDataException or ArgumentException or NotSupportedException) { }
    }
}

[SupportedOSPlatform("windows")]
internal static class GameDesktopShortcut
{
    internal static ShortcutOutcome Create(Preparation prep) => Create(prep, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

    internal static ShortcutOutcome Create(Preparation prep, string desktop)
    {
        try
        {
            var plan = new LaaPatch(prep).Preview();
            if (!plan.AlreadyEnabled) return new(false, "Сначала установите 4GB-патч.");
            return DesktopShortcut.Create(desktop, "Dragon Age Origins (4GB).lnk", plan.Path, "DAO Guide: 4GB game shortcut", plan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        { return new(false, "Не удалось подтвердить установленный 4GB-патч. Ярлык не создан."); }
    }
}