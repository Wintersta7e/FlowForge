using System.Runtime.InteropServices;

namespace FlowForge.Core.Execution;

/// <summary>
/// Gives a file a second name in one step that fails when the name is taken. Outside Windows
/// <see cref="File.Move(string, string, bool)"/> without overwrite looks first and renames after, and the rename
/// replaces a file that another program put there in between.
/// </summary>
internal static class HardLink
{
    private const int NameTaken = 17; // EEXIST, the same on Linux and macOS

    /// <summary>
    /// True when <paramref name="newName"/> now names <paramref name="existing"/>. False when no link can be made:
    /// on Windows, whose own move is already one step, and on a file system without hard links. Throws
    /// <see cref="IOException"/> when the name is taken.
    /// </summary>
    public static bool TryCreate(string existing, string newName)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        if (Link(existing, newName) == 0)
        {
            return true;
        }

        return Marshal.GetLastPInvokeError() == NameTaken
            ? throw new IOException($"'{newName}' appeared during the run; refusing to replace it.")
            : false;
    }

    [DllImport("libc", EntryPoint = "link", SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int Link(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string existing,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newName);
}
