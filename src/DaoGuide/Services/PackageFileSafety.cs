using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DaoGuide;

// Conservative NTFS evidence. Unsupported or unreadable metadata fails closed.
internal static class PackageFileSafety
{
    internal sealed record Identity(uint Volume, uint IndexHigh, uint IndexLow, uint Attributes, string SecurityHash);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out NativeInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, byte[] buffer, uint size);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle file, uint type, uint flags, out IntPtr owner,
        out IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr descriptor);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static IOException Bad(string detail) => new("Безопасность NTFS не подтверждена: " + detail);
    internal static SafeFileHandle OpenMetadata(string path, bool directory, bool pin = false)
    {
        if (!OperatingSystem.IsWindows()) throw Bad("требуется Windows.");
        path = Preparation.SafePath(path);
        // FILE_READ_ATTRIBUTES | READ_CONTROL, share READ/WRITE (and DELETE only when non-pinning),
        // OPEN_EXISTING, OPEN_REPARSE_POINT, BACKUP_SEMANTICS for directory.
        var handle = CreateFile(path, 0x20080, pin ? 3u : 7u, IntPtr.Zero, 3,
            0x00200000 | (directory ? 0x02000000u : 0u), IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); throw Bad("не удалось открыть метаданные."); }
        return handle;
    }

    internal static void CheckOrdinaryFile(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows() || !GetFileInformationByHandle(handle, out var info) || info.Links != 1
            || (info.Attributes & ((uint)FileAttributes.ReparsePoint | (uint)FileAttributes.Directory)) != 0)
            throw Bad("тип исходного файла или жёсткие ссылки.");
    }

    internal static Identity Evidence(SafeFileHandle handle, bool directory, bool allowOuterMarkOfTheWeb = false)
    {
        if (!GetFileInformationByHandle(handle, out var info)
            || (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0
            || ((info.Attributes & (uint)FileAttributes.Directory) != 0) != directory
            || (!directory && info.Links != 1))
            throw Bad("тип, идентичность или жёсткие ссылки.");
        CheckStreams(handle, directory, allowOuterMarkOfTheWeb);
        return new(info.VolumeSerial, info.IndexHigh, info.IndexLow, info.Attributes, SecurityHash(handle));
    }

    internal static Identity Evidence(string path, bool directory, bool allowOuterMarkOfTheWeb = false)
    {
        using var handle = OpenMetadata(path, directory);
        return Evidence(handle, directory, allowOuterMarkOfTheWeb);
    }

    private static void CheckStreams(SafeFileHandle handle, bool directory, bool allowOuterMarkOfTheWeb)
    {
        byte[] buffer = new byte[65536];
        // FileStreamInfo = 7; ERROR_HANDLE_EOF = 38 means no streams (normal for a directory).
        if (!GetFileInformationByHandleEx(handle, 7, buffer, (uint)buffer.Length))
        {
            if (directory && Marshal.GetLastWin32Error() == 38) return;
            throw Bad("потоки файла недоступны.");
        }
        int offset = 0; bool data = false, motw = false;
        while (true)
        {
            if (offset > buffer.Length - 24) throw Bad("неверный список потоков.");
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));
            uint bytes = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset + 4));
            if (bytes == 0 || bytes % 2 != 0 || bytes > buffer.Length - offset - 24)
                throw Bad("неверное имя потока.");
            string name = Encoding.Unicode.GetString(buffer, offset + 24, (int)bytes);
            long length = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(offset + 8));
            if (length < 0) throw Bad("неверный размер потока.");
            if (name == "::$DATA" && !data) data = true;
            else if (!directory && allowOuterMarkOfTheWeb && name == ":Zone.Identifier:$DATA" && !motw && length <= 4096) motw = true;
            else throw Bad("обнаружен именованный поток данных.");
            if (next == 0)
            {
                if (!data && !directory) throw Bad("основной поток не обнаружен.");
                return;
            }
            if (next % 8 != 0 || next < 24 + bytes || next > buffer.Length - offset)
                throw Bad("неверный список потоков.");
            offset += (int)next;
        }
    }

    private static string SecurityHash(SafeFileHandle handle)
    {
        // SE_FILE_OBJECT=1, OWNER|GROUP|DACL=7. No SACL request (would require special privilege).
        uint error = GetSecurityInfo(handle, 1, 7, out var owner, out var group, out var dacl, IntPtr.Zero, out var descriptor);
        if (error != 0 || descriptor == IntPtr.Zero) throw Bad("владелец или DACL недоступны.");
        try
        {
            uint length = GetSecurityDescriptorLength(descriptor);
            if (owner == IntPtr.Zero || group == IntPtr.Zero || dacl == IntPtr.Zero || length is 0 or > 65536)
                throw Bad("неподдерживаемый ACL.");
            byte[] data = new byte[length];
            Marshal.Copy(descriptor, data, 0, (int)length);
            return Convert.ToHexString(SHA256.HashData(data));
        }
        finally { _ = LocalFree(descriptor); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, IntPtr info, uint size);

    // Rename the verified directory handle to an absolute path under retained, verified parent handles.
    // ReplaceIfExists is false. No descendant handles are held: Windows denies directory renames with
    // them open, so full tree evidence must be verified immediately before and afterwards.
    internal static void MoveDirectory(string source, string destination, Identity expected)
    {
        source = Preparation.SafePath(source);
        destination = Preparation.SafePath(destination);
        string parent = Path.GetDirectoryName(destination)!;
        string name = destination;
        using var origin = CreateFile(source, 0x30080, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        using var targetParent = CreateFile(parent, 0x20084, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (origin.IsInvalid || targetParent.IsInvalid || Evidence(origin, true) != expected
            || Evidence(source, true) != expected || Evidence(targetParent, true) != Evidence(parent, true))
            throw Bad("исходный или целевой каталог изменился.");
        byte[] chars = Encoding.Unicode.GetBytes(name);
        int rootOffset = IntPtr.Size == 8 ? 8 : 4;
        int lengthOffset = rootOffset + IntPtr.Size, nameOffset = lengthOffset + 4;
        int size = nameOffset + chars.Length + 2;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, buffer, size);
            Marshal.WriteIntPtr(buffer, rootOffset, IntPtr.Zero);
            Marshal.WriteInt32(buffer, lengthOffset, chars.Length);
            Marshal.Copy(chars, 0, IntPtr.Add(buffer, nameOffset), chars.Length);
            // FileRenameInfo=3; the zero-initialized ReplaceIfExists/Flags field prohibits replacement.
            if (!SetFileInformationByHandle(origin, 3, buffer, (uint)size))
                throw new IOException("Отказ безопасного перемещения каталога, Win32 " + Marshal.GetLastWin32Error());
            if (Evidence(origin, true) != expected || Evidence(destination, true) != expected)
                throw Bad("идентичность перемещённой папки не подтверждена.");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }


    // Keep parent directory handles without share-delete during a move. This prevents replacing
    // those verified parents by ordinary renames; it is not protection against a hostile kernel/process.
    internal sealed class ParentPins : IDisposable
    {
        private readonly List<(string Path, SafeFileHandle Handle, Identity Evidence)> pins = [];
        internal ParentPins(params string[] parents)
        {
            try
            {
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var parent in parents)
                    for (string? p = Preparation.SafePath(parent); p != null; p = Path.GetDirectoryName(p))
                        paths.Add(p);
                foreach (var p in paths.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var handle = OpenMetadata(p, true, pin: true);
                    try { pins.Add((p, handle, Evidence(handle, true))); }
                    catch { handle.Dispose(); throw; }
                }
            }
            catch { Dispose(); throw; }
        }
        internal void Verify()
        {
            foreach (var p in pins)
            {
                if (Evidence(p.Handle, true) != p.Evidence || Evidence(p.Path, true) != p.Evidence)
                    throw Bad("родительский каталог изменился.");
            }
        }
        public void Dispose()
        {
            foreach (var p in pins.AsEnumerable().Reverse()) p.Handle.Dispose();
            pins.Clear();
        }
    }
}
