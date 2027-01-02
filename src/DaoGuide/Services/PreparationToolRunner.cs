using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;

namespace DaoGuide;

public enum GameTool { DlcRegistration, DlcService, Daupdater }

public sealed class PreparationToolRunner
{
    private readonly Preparation prep;
    private readonly Action<ProcessStartInfo> launch;
    public PreparationToolRunner(Preparation prep, Action<ProcessStartInfo>? launch = null)
    {
        this.prep = prep;
        this.launch = launch ?? (info => { using var process = Process.Start(info); if (process == null) throw new IOException("Запуск не подтверждён."); });
    }
    public string PathFor(GameTool tool) => prep.ToolPath(tool switch
    {
        GameTool.DlcRegistration => @"redist\DAOU_UpdateAddinsXML_Steam.exe",
        GameTool.DlcService => @"redist\DAUServiceSetup_Steam.exe",
        GameTool.Daupdater => @"bin_ship\DAUpdater.exe",
        _ => throw new InvalidDataException("Неизвестная утилита игры.")
    });

    public bool Run(GameTool tool, bool confirmed)
    {
        if (!confirmed) return false;
        if (prep.IsGameRunning) throw new IOException("Закройте игру и её настройки.");
        string path = PathFor(tool);
        if (!OperatingSystem.IsWindows() || !new DriveInfo(Path.GetPathRoot(path)!).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Безопасный запуск поддерживается только на локальном NTFS; используйте ручную инструкцию.");
        if (!File.Exists(path)) throw new IOException("Утилита не найдена. Проверьте целостность игры через Steam.");
        using var pins = new PackageFileSafety.ParentPins(Path.GetDirectoryName(path)!);
        using var metadata = PackageFileSafety.OpenMetadata(path, false, pin: true);
        var evidence = PackageFileSafety.Evidence(metadata, false);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
        try
        {
            if (!pe.PEHeaders.IsExe || pe.PEHeaders.PEHeader == null || pe.PEHeaders.CoffHeader.Machine is not (Machine.I386 or Machine.Amd64))
                throw new InvalidDataException("Неверный формат утилиты игры.");
        }
        catch (BadImageFormatException ex) { throw new InvalidDataException("Повреждён заголовок утилиты.", ex); }
        pins.Verify();
        if (PackageFileSafety.Evidence(path, false) != evidence || PackageFileSafety.Evidence(metadata, false) != evidence
            || prep.IsGameRunning)
            throw new IOException("Утилита или состояние игры изменились.");
        // Structural checks establish a local ordinary PE, not its authenticity. Caller must explicitly confirm.
        launch(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! });
        return true;
    }
}