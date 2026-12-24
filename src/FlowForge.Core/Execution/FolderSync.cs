using System.Runtime.InteropServices;

namespace FlowForge.Core.Execution;

/// <summary>
/// Waits until the names in a folder are on disk. Flushing a file saves its bytes, not the name it was just given, so a
/// power cut could leave the delete of an original on disk and the name of its copy not.
/// </summary>
internal static class FolderSync
{
    private const int NoAccess = 13; // EACCES, the same on Linux and macOS

    // EINVAL and ENOSYS, ENOTSUP and EOPNOTSUPP, which differ between Linux and macOS: the file system syncs no folder.
    private static readonly int[] NotSupported = OperatingSystem.IsMacOS() ? [22, 78, 45, 102] : [22, 38, 95];

    /// <summary>
    /// Returns once the disk holds the names in <paramref name="folder"/>, or at once where nothing can be asked: on
    /// Windows, which has no such call for a folder, on a file system that knows none, and in a folder this user may
    /// not read. Throws <see cref="IOException"/> when the disk reports an error.
    /// </summary>
    public static void ToDisk(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        int handle = Open(folder, 0);
        if (handle < 0)
        {
            ThrowUnless(folder, NoAccess);
            return;
        }

        try
        {
            if (FSync(handle) != 0)
            {
                ThrowUnless(folder, NotSupported);
            }
        }
        finally
        {
            _ = Close(handle);
        }
    }

    private static void ThrowUnless(string folder, params int[] harmless)
    {
        int error = Marshal.GetLastPInvokeError();
        if (!harmless.Contains(error))
        {
            throw new IOException($"The names in '{folder}' could not be written to the disk: {Marshal.GetPInvokeErrorMessage(error)}");
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int readOnly);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int FSync(int handle);

    [DllImport("libc", EntryPoint = "close")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int Close(int handle);
}
