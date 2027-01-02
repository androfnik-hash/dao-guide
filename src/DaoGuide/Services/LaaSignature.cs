using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DaoGuide;

// Conservative Authenticode check: reject any embedded signing attempt, catalog membership
// or indeterminate signature-provider result. Certificate table itself is checked in LaaPatch.
internal static class LaaSignature
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Path;
        public IntPtr File, Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallback, SipClient;
        public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData, UrlReference;
        public uint ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem,
        string algorithm, IntPtr strongPolicy, uint flags);
    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, SafeFileHandle file,
        ref uint length, [Out] byte[]? hash, uint flags);
    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, uint length,
        uint flags, IntPtr previous);
    [DllImport("wintrust.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, uint flags);
    [DllImport("wintrust.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

    internal static void RequireUnsigned(FileStream file, string path)
    {
        // WTD_UI_NONE, WTD_CHOICE_FILE; no UI or online revocation/network retrieval.
        var info = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = path,
            File = file.SafeFileHandle.DangerousGetHandle(), Subject = IntPtr.Zero };
        IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(info, pointer, false);
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(),
                UiChoice = 2, RevocationChecks = 0, UnionChoice = 1, FileInfo = pointer,
                StateAction = 0, ProviderFlags = 0x1000 | 0x10 };
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            int status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            if (status != unchecked((int)0x800B0100)) // TRUST_E_NOSIGNATURE only
                throw new InvalidDataException("Подпись присутствует или не удалось надёжно проверить её отсутствие.");
        }
        finally
        {
            Marshal.DestroyStructure<TrustFile>(pointer);
            Marshal.FreeHGlobal(pointer);
        }

        // Catalog signatures can be valid even without an embedded certificate table.
        CheckCatalog(file, "SHA256");
        CheckCatalog(file, "SHA1");
        file.Position = 0;
    }

    private static void CheckCatalog(FileStream file, string algorithm)
    {
        if (!CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr.Zero, algorithm, IntPtr.Zero, 0)
            || admin == IntPtr.Zero)
            throw new InvalidDataException("Не удалось проверить каталог подписей Windows.");
        try
        {
            uint length = 0;
            file.Position = 0;
            if (!CryptCATAdminCalcHashFromFileHandle2(admin, file.SafeFileHandle, ref length, null, 0)
                || length is 0 or > 64)
                throw new InvalidDataException("Не удалось вычислить каталожный хеш файла.");
            byte[] hash = new byte[length];
            file.Position = 0;
            if (!CryptCATAdminCalcHashFromFileHandle2(admin, file.SafeFileHandle, ref length, hash, 0)
                || length != hash.Length)
                throw new InvalidDataException("Не удалось вычислить каталожный хеш файла.");
            var catalog = CryptCATAdminEnumCatalogFromHash(admin, hash, length, 0, IntPtr.Zero);
            int error = Marshal.GetLastWin32Error();
            if (catalog != IntPtr.Zero)
            {
                _ = CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
                throw new InvalidDataException("Файл входит в каталог подписей Windows; автоматическая правка запрещена.");
            }
            // No match is commonly ERROR_NOT_FOUND, or no extended error.
            if (error is not (0 or 1168))
                throw new InvalidDataException("Проверка каталога подписей не подтверждена (Win32 " + error + ").");
        }
        finally { _ = CryptCATAdminReleaseContext(admin, 0); }
    }
}