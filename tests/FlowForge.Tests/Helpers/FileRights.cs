using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FlowForge.Tests.Helpers;

/// <summary>Who may do what with a file: its access rules on Windows, its mode elsewhere.</summary>
public static class FileRights
{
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

    public static string Of(string path) => OperatingSystem.IsWindows()
        ? new FileInfo(path).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access)
        : File.GetUnixFileMode(path).ToString();
}
