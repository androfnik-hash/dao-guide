using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DaoGuide;

// ReplaceFile preserves DACLs but not the byte layout of a self-relative security
// descriptor. Compare the owner/group SIDs and complete ordered DACL semantically.
// Never read/change SACLs (audit or integrity labels) or drop ACE masks/flags.
// https://learn.microsoft.com/en-us/windows/win32/secauthz/security-descriptor-control
internal static class LaaSecurity
{
    internal sealed record Description(string Owner, string Group, int Flags, string Fingerprint, int Revision, int Count, string AclDigest, string AceDigest);
    private const uint OwnerGroupDacl = 7;

    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle file, uint type, uint flags,
        out IntPtr owner, out IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr descriptor);
    [DllImport("advapi32.dll")]
    private static extern uint SetSecurityInfo(SafeFileHandle file, uint type, uint flags,
        IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    private static InvalidDataException Bad(string message) => new(message);

    private static Description Describe(IntPtr descriptor)
    {
        if (!OperatingSystem.IsWindows()) throw Bad("Требуется Windows.");
        uint length = GetSecurityDescriptorLength(descriptor);
        if (length is 0 or > 65536) throw Bad("Недопустимый дескриптор безопасности.");
        var bytes = new byte[length];
        Marshal.Copy(descriptor, bytes, 0, (int)length);
        var raw = new RawSecurityDescriptor(bytes, 0);
        if (raw.Owner == null || raw.Group == null || raw.DiscretionaryAcl == null
            || !raw.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent))
            throw Bad("Владелец, группа или обычный DACL не подтверждены.");
        // Preserve the actual DACL inheritance/protection policy and every ordered ACE.
        // Defaulted owner/group are provenance, DACL_DEFAULTED is not stored physically;
        // SELF_RELATIVE affects serialization only. SACL flags are outside queried scope.
        // Unknown/legacy DACL flags are not treated as equivalent.
        int flags = (int)raw.ControlFlags & 0x15c4; // PRESENT, UNTRUSTED, SERVER, AUTO_REQ/INHERITED, PROTECTED
        var acl = raw.DiscretionaryAcl;
        byte[] orderedAcl = new byte[acl.BinaryLength];
        acl.GetBinaryForm(orderedAcl, 0);
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(raw.Owner.Value);
            writer.Write(raw.Group.Value);
            writer.Write(flags);
            writer.Write(acl.Revision);
            writer.Write(acl.Count);
            writer.Write(orderedAcl.Length);
            writer.Write(orderedAcl);
        }
        using var aceBuffer = new MemoryStream();
        using (var writer = new BinaryWriter(aceBuffer, System.Text.Encoding.UTF8, leaveOpen: true))
            foreach (GenericAce ace in acl)
            {
                byte[] entry = new byte[ace.BinaryLength];
                ace.GetBinaryForm(entry, 0);
                writer.Write(entry.Length);
                writer.Write(entry);
            }
        return new(raw.Owner.Value, raw.Group.Value, flags, Convert.ToHexString(SHA256.HashData(buffer.ToArray())),
            acl.Revision, acl.Count, Convert.ToHexString(SHA256.HashData(orderedAcl)), Convert.ToHexString(SHA256.HashData(aceBuffer.ToArray())));
    }

    internal static Description Capture(SafeFileHandle handle)
    {
        uint result = GetSecurityInfo(handle, 1, OwnerGroupDacl, out var owner, out var group,
            out var dacl, IntPtr.Zero, out var descriptor);
        if (result != 0 || descriptor == IntPtr.Zero)
        {
            if (descriptor != IntPtr.Zero) _ = LocalFree(descriptor);
            throw Bad("Не удалось прочитать права файла (Win32 " + result + ").");
        }
        try
        {
            if (owner == IntPtr.Zero || group == IntPtr.Zero || dacl == IntPtr.Zero)
                throw Bad("Неполный дескриптор безопасности.");
            return Describe(descriptor);
        }
        finally { _ = LocalFree(descriptor); }
    }

    internal static string Fingerprint(SafeFileHandle handle) => Capture(handle).Fingerprint;

    internal static string Fingerprint(string path) => Capture(path).Fingerprint;

    internal static Description Capture(string path)
    {
        using var handle = PackageFileSafety.OpenMetadata(path, false, pin: true);
        var identity = PackageFileSafety.Evidence(handle, false);
        var description = Capture(handle);
        if (PackageFileSafety.Evidence(handle, false) != identity || PackageFileSafety.Evidence(path, false) != identity)
            throw Bad("Права файла изменились при сверке.");
        return description;
    }

    // Diagnostic categories only: no SID, ACL bytes, security hash or paths enter CI logs.
    internal static string Difference(Description before, Description after) =>
        $"ownerEq={before.Owner == after.Owner};groupEq={before.Group == after.Group};" +
        $"flags={before.Flags:X4}/{after.Flags:X4};revision={before.Revision}/{after.Revision};" +
        $"count={before.Count}/{after.Count};aclEq={before.AclDigest == after.AclDigest};" +
        $"aceEq={before.AceDigest == after.AceDigest}";

    // Only the newly-created staged replacement is written, never the existing game EXE.
    // If ACLs cannot be copied with current rights or exact semantics differ, fail closed.
    internal static PackageFileSafety.Identity PrepareReplacement(SafeFileHandle source, string destination,
        string expectedFingerprint, PackageFileSafety.Identity staged)
    {
        var original = Capture(source);
        if (original.Fingerprint != expectedFingerprint
            || PackageFileSafety.Evidence(destination, false) != staged)
            throw Bad("Источник или временная копия изменились.");
        Description current;
        using (var handle = PackageFileSafety.OpenMetadata(destination, false, pin: true))
        {
            if (PackageFileSafety.Evidence(handle, false) != staged) throw Bad("Временная копия изменена.");
            current = Capture(handle);
        }
        if (current.Fingerprint == expectedFingerprint) return staged;

        bool ownerChanged = current.Owner != original.Owner, groupChanged = current.Group != original.Group;
        // READ_CONTROL | FILE_READ_ATTRIBUTES | WRITE_DAC; WRITE_OWNER only if necessary.
        uint access = 0x60080u | ((ownerChanged || groupChanged) ? 0x80000u : 0u);
        using var replacement = CreateFile(Preparation.SafePath(destination), access, 0, IntPtr.Zero,
            3, 0x00200000, IntPtr.Zero);
        if (replacement.IsInvalid || PackageFileSafety.Evidence(replacement, false) != staged)
            throw Bad("Не удалось безопасно открыть временную копию для сохранения её прав.");

        uint result = GetSecurityInfo(source, 1, OwnerGroupDacl, out var owner, out var group,
            out var dacl, IntPtr.Zero, out var descriptor);
        if (result != 0 || descriptor == IntPtr.Zero)
        {
            if (descriptor != IntPtr.Zero) _ = LocalFree(descriptor);
            throw Bad("Не удалось прочитать права исходного EXE (Win32 " + result + ").");
        }
        try
        {
            if (owner == IntPtr.Zero || group == IntPtr.Zero || dacl == IntPtr.Zero
                || Describe(descriptor).Fingerprint != expectedFingerprint)
                throw Bad("Права исходного файла изменились.");
            uint securityInfo = 4u | ((original.Flags & 0x1000) != 0 ? 0x80000000u : 0x20000000u);
            if (ownerChanged) securityInfo |= 1;
            if (groupChanged) securityInfo |= 2;
            result = SetSecurityInfo(replacement, 1, securityInfo,
                ownerChanged ? owner : IntPtr.Zero, groupChanged ? group : IntPtr.Zero, dacl, IntPtr.Zero);
            if (result != 0) throw Bad("Не удалось сохранить права во временной копии (Win32 " + result + ").");
        }
        finally { _ = LocalFree(descriptor); }
        var secured = PackageFileSafety.Evidence(replacement, false);
        if (secured.Volume != staged.Volume || secured.IndexHigh != staged.IndexHigh || secured.IndexLow != staged.IndexLow
            || secured.Attributes != staged.Attributes || Capture(replacement).Fingerprint != expectedFingerprint)
            throw Bad("Точные права временной копии не совпадают с исходными.");
        return secured;
    }
}