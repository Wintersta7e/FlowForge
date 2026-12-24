using FlowForge.Core.Execution;
using FlowForge.Tests.Helpers;
using FluentAssertions;

namespace FlowForge.Tests.Execution;

public class FolderSyncTests
{
    [Fact]
    public void Folder_with_a_name_outside_ascii_is_synced()
    {
        using var dir = new TempDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(dir.Path, "Übersee ñ")).FullName;

        Action sync = () => FolderSync.ToDisk(folder);

        sync.Should().NotThrow();
    }

    /// <summary>The system's own folder of processes is on no disk and answers that it cannot be synced.</summary>
    [Fact]
    public void File_system_that_syncs_no_folder_is_no_error()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Action sync = () => FolderSync.ToDisk("/proc/self");

        sync.Should().NotThrow();
    }

    /// <summary>Windows has no such call, so nothing is asked there.</summary>
    [Fact]
    public void Folder_that_cannot_be_opened_is_an_error()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string missing = Path.Combine(dir.Path, "missing");

        Action sync = () => FolderSync.ToDisk(missing);

        sync.Should().Throw<IOException>().WithMessage($"*'{missing}'*");
    }
}
