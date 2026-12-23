using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FlowForge.Core.Execution;

/// <summary>
/// Tells whether a program still has a file open for writing. Windows refuses to open such a file for
/// delivery in the first place; Linux opens it, and a writer that pauses leaves size and write time unchanged.
/// </summary>
internal static class OpenWriterProbe
{
    // Linux fcntl commands and values, the same on every architecture .NET runs on.
    private const int SetLease = 1024;
    private const int SetSignal = 10;
    private const int ReadLease = 0;
    private const int SignalIgnoredByDefault = 23; // SIGURG
    private const int WouldBlock = 11; // EAGAIN

    /// <summary>
    /// True when the kernel refuses a read lease because the file is open for writing. False when it is not,
    /// and also when nothing can be told: outside Linux, on a file system without leases, or on a file of
    /// another user. Closing the handle gives the lease back.
    /// </summary>
    public static bool IsOpenForWriting(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        // A writer that opens the file while the lease is held makes the kernel signal this process. The default
        // signal, SIGIO, would end it, so one that is ignored by default is chosen first.
        return Fcntl(file, SetSignal, SignalIgnoredByDefault) != -1
            && Fcntl(file, SetLease, ReadLease) == -1
            && Marshal.GetLastPInvokeError() == WouldBlock;
    }

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int Fcntl(SafeFileHandle file, int command, int argument);
}
