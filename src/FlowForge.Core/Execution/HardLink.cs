using System.Runtime.InteropServices;

namespace FlowForge.Core.Execution;

/// <summary>
/// Gives a file a second name in one step that fails when the name is taken. The second name keeps all the file has,
/// alternate streams and dates included, and needs no room.
/// </summary>
internal static class HardLink
{
    // ERROR_ALREADY_EXISTS on Windows, EEXIST on Linux and macOS.
    private static readonly int NameTaken = OperatingSystem.IsWindows() ? 183 : 17;

    /// <summary>
    /// True when <paramref name="newName"/> now names <paramref name="existing"/>. False when no link can be made, as on
    /// a file system without hard links. Throws <see cref="IOException"/> when the name is taken.
    /// </summary>
    public static bool TryCreate(string existing, string newName)
    {
        // Both names would be read-only, and Windows deletes no such name, so the second one could not go again.
        if (OperatingSystem.IsWindows() && File.GetAttributes(existing).HasFlag(FileAttributes.ReadOnly))
        {
            return false;
        }

        bool created = OperatingSystem.IsWindows()
            ? CreateHardLink(AnyLength(newName), AnyLength(existing), 0)
            : Link(existing, newName) == 0;
        return created || (Marshal.GetLastPInvokeError() == NameTaken
            ? throw new IOException($"'{newName}' appeared during the run; refusing to replace it.")
            : false);
    }

    /// <summary>
    /// Gives the file at <paramref name="path"/> a name that is free, and fails when it is not. Outside Windows, whose
    /// own move is one step, <see cref="File.Move(string, string, bool)"/> without overwrite looks first and renames
    /// after, and the rename replaces a file that another program put there in between. A link does not, and leaves the
    /// old name for the caller to delete.
    /// </summary>
    public static void MoveToFreeName(string path, string freeName)
    {
        if (OperatingSystem.IsWindows() || !TryCreate(path, freeName))
        {
            File.Move(path, freeName, overwrite: false);
        }
    }

    /// <summary>The form of a path Windows takes at any length; .NET does the same for its own calls.</summary>
    internal static string AnyLength(string path)
    {
        string full = Path.GetFullPath(path);
        return full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal) ? full
            : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..]
            : @"\\?\" + full;
    }

    [DllImport("libc", EntryPoint = "link", SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int Link(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string existing,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newName);

    [DllImport("kernel32", EntryPoint = "CreateHardLinkW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newName, string existing, nint reserved);
}
