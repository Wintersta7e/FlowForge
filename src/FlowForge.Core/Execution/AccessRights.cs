using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;

namespace FlowForge.Core.Execution;

/// <summary>Who may do what with a file: its access rules on Windows, its mode elsewhere.</summary>
internal static class AccessRights
{
    private const uint PersistentAccessRules = 0x8;

    private const UnixFileMode ReadWriteRun =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>How the run makes a file it writes beside others. One that is to get another file's rights is its owner's alone until then.</summary>
    public static FileStreamOptions NewFile(bool getsRights, FileOptions more = FileOptions.None)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = FileOptions.Asynchronous | more,
        };
        if (getsRights && !OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return options;
    }

    /// <summary>
    /// Gives the open file <paramref name="to"/> the rights of the one at <paramref name="from"/>. Does nothing on a
    /// disk that has none, such as exFAT. Throws <see cref="IOException"/> when they cannot be given.
    /// </summary>
    public static void Copy(string from, FileStream to)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (HasRules(to.SafeFileHandle))
                {
                    // Rules that were read count as unchanged and would not be written, so they go into a new object.
                    byte[] rules = new FileInfo(from).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm();
                    var rights = new FileSecurity();
                    rights.SetSecurityDescriptorBinaryForm(rules, AccessControlSections.Access);
                    new FileInfo(to.Name).SetAccessControl(rights);
                }

                return;
            }

            // The set-user, set-group and sticky bits stay behind: other bytes must not run with somebody's rights.
            UnixFileMode mode = File.GetUnixFileMode(from) & ReadWriteRun;

            // Where the disk has no modes, both files have the same one and setting it may fail.
            if (mode != File.GetUnixFileMode(to.SafeFileHandle))
            {
                File.SetUnixFileMode(to.SafeFileHandle, mode);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new IOException($"The access rights of '{from}' could not be kept: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Deletes a file the run made. Rights it was given may forbid that on Windows; then it gets those of its folder first.
    /// </summary>
    public static void DeleteOwn(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            var folders = new FileSecurity();
            folders.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            new FileInfo(path).SetAccessControl(folders);
            File.Delete(path);
        }
    }

    /// <summary>Whether the Windows disk that holds the file keeps access rules. In doubt it does.</summary>
    private static bool HasRules(SafeFileHandle file) =>
        !GetVolumeInformationByHandle(file, 0, 0, 0, 0, out uint flags, 0, 0) || (flags & PersistentAccessRules) != 0;

    [DllImport("kernel32", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandle(
        SafeFileHandle file, nint name, uint nameSize, nint serialNumber, nint longestName, out uint flags, nint fileSystem, uint fileSystemSize);
}
