using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace FlowForge.Tests.Helpers;

/// <summary>Who may do what with a file: its access rules on Windows, its mode elsewhere.</summary>
public static class FileRights
{
    private const uint QueryAndAdjustPrivileges = 0x28;

    /// <summary>Only the current user may open the file, and it takes nothing over from its folder.</summary>
    public static void MakePrivate(string path, bool mayWrite = true)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | (mayWrite ? UnixFileMode.UserWrite : UnixFileMode.None));
            return;
        }

        using var user = WindowsIdentity.GetCurrent();
        var rights = new FileSecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rights.AddAccessRule(new FileSystemAccessRule(user.User!, mayWrite ? FileSystemRights.FullControl : FileSystemRights.Read, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(rights);
    }

    /// <summary>Windows only: the user may read the file's content, but not its access rules, not even as its owner.</summary>
    [SupportedOSPlatform("windows")]
    public static void HideRules(string path)
    {
        ObeyRules();
        using var user = WindowsIdentity.GetCurrent();
        var rights = new FileSecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier who in new[] { user.User!, new SecurityIdentifier(WellKnownSidType.WinCreatorOwnerRightsSid, null) })
        {
            rights.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.ReadData | FileSystemRights.ReadAttributes, AccessControlType.Allow));
        }

        new FileInfo(path).SetAccessControl(rights);
    }

    /// <summary>Windows only: the user may do everything in the folder, or everything but delete files whose own rights forbid it.</summary>
    [SupportedOSPlatform("windows")]
    public static void AllowInFolder(string folder, bool mayDeleteAnyFile)
    {
        ObeyRules();
        using var user = WindowsIdentity.GetCurrent();
        var rights = new DirectorySecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rights.AddAccessRule(new FileSystemAccessRule(
            user.User!,
            mayDeleteAnyFile ? FileSystemRights.FullControl : FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        new DirectoryInfo(folder).SetAccessControl(rights);
    }

    /// <summary>
    /// The rights as text. On Windows without the mark AI, which says how the rules were written and lets nobody do more or less.
    /// </summary>
    public static string Of(string path) => OperatingSystem.IsWindows()
        ? new FileInfo(path).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access)
            .Replace("AI(", "(", StringComparison.Ordinal)
        : File.GetUnixFileMode(path).ToString();

    /// <summary>
    /// An administrator's process may hold two privileges that pass over access rules, and a shell that switches them on
    /// hands them to the tests it starts. Switched off here for the whole test process; most users never have them.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void ObeyRules()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Check(OpenProcessToken(process.SafeHandle, QueryAndAdjustPrivileges, out SafeAccessTokenHandle token));
        using (token)
        {
            foreach (string name in new[] { "SeBackupPrivilege", "SeRestorePrivilege" })
            {
                var off = new OnePrivilege { Count = 1 };
                Check(LookupPrivilegeValue(null, name, out off.Id));

                // A privilege the process does not hold is no error.
                Check(AdjustTokenPrivileges(token, false, ref off, 0, 0, 0));
            }
        }
    }

    private static void Check(bool worked)
    {
        if (!worked)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [DllImport("advapi32", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long id);

    [DllImport("advapi32", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref OnePrivilege change, uint size, nint before, nint beforeSize);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct OnePrivilege
    {
        public uint Count;
        public long Id;
        public uint Attributes;
    }
}
