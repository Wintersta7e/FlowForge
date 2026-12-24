using System.Diagnostics;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>One folder reached by two paths that no link explains is one folder: a bind mount, or a drive made with subst.</summary>
public class FolderMapTests
{
    private readonly ITestOutputHelper _output;

    public FolderMapTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Disk_names_each_folder_once()
    {
        using var dir = new TempDirectory();
        string one = Directory.CreateDirectory(Path.Combine(dir.Path, "one")).FullName;
        string two = Directory.CreateDirectory(Path.Combine(dir.Path, "two")).FullName;
        string file = Path.Combine(one, "f.txt");
        File.WriteAllText(file, "x");

        if (OperatingSystem.IsMacOS())
        {
            FolderIdentity.Of(one).Should().BeNull();
            return;
        }

        FolderIdentity.Of(one).Should().NotBeNull().And.Be(FolderIdentity.Of(one + Path.DirectorySeparatorChar));
        FolderIdentity.Of(one).Should().NotBe(FolderIdentity.Of(two));
        FolderIdentity.Of(file).Should().BeNull("a file is no folder");
        FolderIdentity.Of(Path.Combine(dir.Path, "none")).Should().BeNull();
    }

    [Fact]
    public void Everything_below_two_paths_to_one_folder_gets_one_form()
    {
        using var dir = new TempDirectory();
        string one = Directory.CreateDirectory(Path.Combine(dir.Path, "one")).FullName;
        string two = Directory.CreateDirectory(Path.Combine(dir.Path, "two")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(dir.Path, "other")).FullName;
        var map = new FolderMap(path => new[] { one, two }.Contains(path, StringComparer.Ordinal) ? new FolderIdentity("disk", 1) : string.Equals(path, other, StringComparison.Ordinal) ? new FolderIdentity("disk", 2) : null);

        map.Resolve(Path.Combine(two, "new", "f.txt")).Should().Be(Path.Combine(two, "new", "f.txt"));
        map.Resolve(Path.Combine(one, "new", "f.txt")).Should().Be(Path.Combine(two, "new", "f.txt"));
        map.Resolve(Path.Combine(other, "f.txt")).Should().Be(Path.Combine(other, "f.txt"));
        map.IsWithin(Path.Combine(one, "new", "f.txt"), two).Should().BeTrue();
        map.IsWithin(one, two).Should().BeTrue();
        map.IsWithin(other, two).Should().BeFalse();
        map.IsWithin(dir.Path, two).Should().BeFalse();
    }

    /// <summary>Two outputs reach one folder by two paths: the second file gets a number.</summary>
    [Fact]
    public async Task Claims_by_two_paths_to_one_folder_meet()
    {
        using var dir = new TempDirectory();
        string one = Directory.CreateDirectory(Path.Combine(dir.Path, "one")).FullName;
        string two = Directory.CreateDirectory(Path.Combine(dir.Path, "two")).FullName;
        var registry = new DestinationRegistry { Folders = new FolderMap(path => new[] { one, two }.Contains(path, StringComparer.Ordinal) ? new FolderIdentity("disk", 1) : null) };

        string[] names = await Task.WhenAll(new[] { one, two }.Select(async (folder, i) =>
        {
            string content = Path.Combine(dir.Path, $"{i}.txt");
            await File.WriteAllTextAsync(content, i == 0 ? "first" : "second one");
            var job = new FileJob { OriginalPath = content, CurrentPath = content, ContentPath = content };
            return Path.GetFileName((await registry.ClaimAsync(job, folder, Path.Combine(folder, "new.txt"), overwrite: false, backupSuffix: null)).Path);
        }));

        names.Should().BeEquivalentTo("new.txt", "new_1.txt");
    }

    /// <summary>
    /// A drive copied block by block may carry the numbers of the first one. Both folders are then taken for one, and still
    /// no file counts as saved that is not, and no original is passed over.
    /// </summary>
    [Theory]
    [InlineData(false, "copy")]
    [InlineData(true, "copy")]
    [InlineData(true, "move")]
    public async Task Copied_drive_that_passes_for_the_first_one_hides_no_file(bool overwrite, string mode)
    {
        using var dir = new TempDirectory();
        string original = Path.Combine(dir.Path, "drive", "results", "a.txt");
        string copy = Path.Combine(dir.Path, "copied", "results", "a.txt");
        foreach ((string path, string text) in new[] { (original, "one"), (copy, "two") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text);
        }

        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(dir.Path, "drive"), recursive = true })
            .AddOutput("FolderOutput", new { path = Path.GetDirectoryName(copy), mode, overwrite })
            .Build();
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
        {
            IdentifyFolder = path => FolderIdentity.Of(path.Replace("copied", "drive", StringComparison.Ordinal)),
        };

        foreach (bool dryRun in new[] { true, false })
        {
            ExecutionResult result = await runner.RunAsync(graph, dryRun);

            result.TotalFiles.Should().Be(1, "the original is no result of this pipeline");
            result.AlreadyThere.Should().Be(0);
            result.Failed.Should().Be(overwrite || dryRun ? 0 : 1);
        }

        (await File.ReadAllTextAsync(copy)).Should().Be(overwrite ? "one" : "two");
        File.Exists(original).Should().Be(mode is "copy");
    }

    /// <summary>
    /// Runs on Windows with a drive made for it. Elsewhere only root may mount, so the bind mount was tried by hand.
    /// </summary>
    [Fact]
    public async Task Output_that_is_the_input_by_another_drive_loses_no_original()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        string drive = FreeDrive();
        Subst(drive, folder);
        try
        {
            string other = drive + Path.DirectorySeparatorChar;
            await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "one");
            await File.WriteAllTextAsync(Path.Combine(folder, "b.txt"), "two");
            FolderIdentity.Of(other).Should().Be(FolderIdentity.Of(folder));
            PathGuard.IsSameFile(Path.Combine(folder, "a.txt"), Path.Combine(other, "a.txt")).Should().BeTrue();

            // Without the disk's word for it, b.txt takes the place of a.txt, and both originals are deleted.
            PipelineGraph graph = PipelineBuilder.New()
                .AddSource("FolderInput", new { path = folder })
                .AddTransform("Sort", new { field = "filename", direction = "desc" })
                .AddTransform("RenameRegex", new { pattern = "^b", replacement = "a" })
                .AddOutput("FolderOutput", new { path = other, mode = "move", overwrite = true })
                .Build();
            OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot);

            forecast.Contradictions().Should().BeEmpty();
            string[] texts = await Task.WhenAll(Directory.GetFiles(folder).Select(path => File.ReadAllTextAsync(path)));
            _output.WriteLine($"[subst] {drive} holds {string.Join(", ", texts)}");
            texts.Should().BeEquivalentTo("one", "two");
        }
        finally
        {
            Subst(drive, "/D");
        }
    }

    /// <summary>
    /// Runs on Windows where the drive's own share can be read, which takes an administrator. Such a share and the folder
    /// it stands for are not known to be one.
    /// </summary>
    [Fact]
    public void Drive_made_of_a_share_is_that_share()
    {
        using var dir = new TempDirectory();
        string share = $@"\\localhost\{dir.Path[0]}${dir.Path[2..]}";
        if (!OperatingSystem.IsWindows() || !Directory.Exists(share))
        {
            return;
        }

        string drive = FreeDrive();
        Subst(drive, share);
        try
        {
            FolderIdentity? identity = FolderIdentity.Of(drive + Path.DirectorySeparatorChar);
            _output.WriteLine($"[share] {drive} is {identity}");
            identity.Should().NotBeNull().And.Be(FolderIdentity.Of(share)).And.NotBe(FolderIdentity.Of(dir.Path));
        }
        finally
        {
            Subst(drive, "/D");
        }
    }

    private static string FreeDrive() => Enumerable.Range(0, 20).Select(i => $"{(char)('Z' - i)}:")
        .First(d => !DriveInfo.GetDrives().Any(known => known.Name.StartsWith(d, StringComparison.OrdinalIgnoreCase)));

    private static void Subst(string drive, string target)
    {
        using Process subst = Process.Start(new ProcessStartInfo("subst", [drive, target]) { UseShellExecute = false })!;
        subst.WaitForExit();
        subst.ExitCode.Should().Be(0);
    }
}
