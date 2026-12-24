using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FlowForge.Core.Execution;

/// <summary>
/// What the system itself calls a folder: where it is and its number there. Two paths with the same identity lead to one
/// folder, also where no link says so: a bind mount, a drive made with <c>subst</c>, or a share by its drive letter and by
/// its name.
/// </summary>
/// <param name="Place">
/// On Linux the number of the mounted disk. On Windows the volume and the path on it: a drive copied block by block has the
/// serial number and the folder numbers of the first one, but not its volume. A folder of the network has the names of its
/// server and share instead, so a share and the folder it stands for are not known to be one.
/// </param>
/// <param name="Folder">The number of the folder.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FolderIdentity(string Place, ulong Folder)
{
    // The statx structure has the same layout on every processor, unlike the one stat fills.
    private const int StatxSize = 256;
    private const int CurrentFolder = -100; // AT_FDCWD
    private const uint TypeAndNumber = 0x101; // STATX_TYPE | STATX_INO
    private const int FileTypeBits = 0xF000;
    private const int FolderType = 0x4000;

    private const uint NameByVolume = 1; // VOLUME_NAME_GUID
    private const uint NameByLetterOrShare = 0; // VOLUME_NAME_DOS
    private const int LongestPath = 32768;

    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    private const uint OpenFolders = 0x0200_0000; // FILE_FLAG_BACKUP_SEMANTICS

    /// <summary>
    /// The identity of the folder at <paramref name="path"/>. Null when no folder is there or nothing tells: on macOS,
    /// which is not asked, on a disk that numbers no folders, and on Windows when the folder has no full name. Its path is
    /// then all there is to go by.
    /// </summary>
    public static FolderIdentity? Of(string path)
    {
        FolderIdentity? identity = OperatingSystem.IsWindows() ? OnWindows(path)
            : OperatingSystem.IsLinux() ? OnLinux(path)
            : null;
        return identity is { Folder: 0 } ? null : identity;
    }

    private static FolderIdentity? OnLinux(string path)
    {
        byte[] status = new byte[StatxSize];
        try
        {
            if (Statx(CurrentFolder, path, 0, TypeAndNumber, status) != 0)
            {
                return null;
            }
        }
        catch (EntryPointNotFoundException)
        {
            // A C library from before 2018.
            return null;
        }

        // Read in the machine's own byte order, as the kernel wrote it.
        return (MemoryMarshal.Read<ushort>(status.AsSpan(28)) & FileTypeBits) == FolderType
            ? new FolderIdentity(MemoryMarshal.Read<ulong>(status.AsSpan(136)).ToString(CultureInfo.InvariantCulture), MemoryMarshal.Read<ulong>(status.AsSpan(32)))
            : null;
    }

    private static FolderIdentity? OnWindows(string path)
    {
        using SafeFileHandle folder = CreateFile(HardLink.AnyLength(path), 0, ShareAll, 0, OpenExisting, OpenFolders, 0);
        if (folder.IsInvalid || !GetFileInformationByHandle(folder, out FileInformation information) || !information.Attributes.HasFlag(FileAttributes.Directory))
        {
            return null;
        }

        // Letter case is left out: a server may give the name as it was asked for, and two folders have two numbers.
        return (FullName(folder, NameByVolume) ?? FullName(folder, NameByLetterOrShare)) is { } name
            ? new FolderIdentity(name.ToUpperInvariant(), ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow)
            : null;
    }

    private static string? FullName(SafeFileHandle folder, uint form)
    {
        char[] name = new char[LongestPath];
        uint length = GetFinalPathNameByHandle(folder, name, (uint)name.Length, form);

        // A drive made of a shared folder may end in a separator where the same folder by its share does not.
        return length is 0 || length >= name.Length ? null : new string(name, 0, (int)length).TrimEnd('\\');
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int Statx(int folder, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [Out] byte[] status);

    [DllImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [DllImport("kernel32", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint form);

    /// <summary>BY_HANDLE_FILE_INFORMATION, whose times are pairs of 32-bit numbers.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
