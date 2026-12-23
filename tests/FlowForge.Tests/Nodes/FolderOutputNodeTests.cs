using System.Text.Json;
using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Outputs;
using FlowForge.Core.Nodes.Base;
using FlowForge.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Nodes;

public class FolderOutputNodeTests
{
    private static Dictionary<string, JsonElement> MakeConfig(object config)
    {
        string json = JsonSerializer.Serialize(config);
        var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    private static async Task ClaimAndConsumeAsync(FolderOutputNode node, FileJob job, RunContext ctx, CancellationToken ct = default)
    {
        DestinationClaim? claim = await node.ClaimDestinationAsync(job, ctx, ct);
        await node.ConsumeAsync(job, claim, ctx, ct);
    }

    /// <summary>The runner deletes a moved original once every delivery of it is in place, so moves run through it.</summary>
    private static Task<ExecutionResult> RunMoveAsync(TempDirectory dir, object outputConfig) =>
        new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
            .RunAsync(PipelineBuilder.New()
                .AddSource("FolderInput", new { path = dir.Path, recursive = false })
                .AddOutput("FolderOutput", outputConfig)
                .Build());

    [Fact]
    public async Task Copy_mode_preserves_source_file()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new { path = dir.OutputPath, mode = "copy" }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        File.Exists(sourcePath).Should().BeTrue("copy mode should preserve the source file");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.Exists(destPath).Should().BeTrue();
        File.ReadAllText(destPath).Should().Be("test content: photo.jpg");
    }

    [Fact]
    public async Task Move_mode_removes_source_file()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");

        ExecutionResult result = await RunMoveAsync(dir, new { path = dir.OutputPath, mode = "move" });

        result.Succeeded.Should().Be(1);
        File.Exists(sourcePath).Should().BeFalse("move mode should remove the source file");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.Exists(destPath).Should().BeTrue();
        File.ReadAllText(destPath).Should().Be("test content: photo.jpg");
    }

    [Fact]
    public async Task DryRun_performs_no_file_operations()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        string destDir = Path.Combine(dir.Path, "nonexistent_output");
        node.Configure(MakeConfig(new { path = destDir, mode = "copy" }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Dry());

        File.Exists(sourcePath).Should().BeTrue("source should be untouched in dry-run");
        Directory.Exists(destDir).Should().BeFalse("destination directory should not be created in dry-run");
    }

    [Fact]
    public void Missing_path_throws_NodeConfigurationException()
    {
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        var config = new Dictionary<string, JsonElement>();

        Action act = () => node.Configure(config);

        act.Should().Throw<NodeConfigurationException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void Empty_or_whitespace_path_throws_friendly_configuration_error(string emptyPath)
    {
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        Dictionary<string, JsonElement> config = MakeConfig(new { path = emptyPath });

        Action act = () => node.Configure(config);

        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*destination folder*");
    }

    [Fact]
    public async Task Output_path_with_trailing_separator_writes_files_successfully()
    {
        // Picking an output folder with a trailing separator must still
        // let files through — the containment check must not see a doubled
        // separator and reject every file as "Path traversal blocked".
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string outputWithTrailingSeparator = dir.OutputPath + Path.DirectorySeparatorChar;

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new { path = outputWithTrailingSeparator, mode = "copy" }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        File.Exists(Path.Combine(dir.OutputPath, "photo.jpg"))
            .Should().BeTrue("trailing separator on the output path must not cause PathGuard to reject the destination");
    }

    [Fact]
    public void Invalid_mode_throws_NodeConfigurationException()
    {
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);

        Action act = () => node.Configure(MakeConfig(new { path = Path.Combine(Path.GetTempPath(), "out"), mode = "link" }));

        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*link*");
    }

    [Fact]
    public async Task Creates_output_directory_if_missing()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        string newOutputDir = Path.Combine(dir.Path, "brand_new_folder");
        Directory.Exists(newOutputDir).Should().BeFalse("directory should not exist before test");

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new { path = newOutputDir, mode = "copy" }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        Directory.Exists(newOutputDir).Should().BeTrue();
        File.Exists(Path.Combine(newOutputDir, "photo.jpg")).Should().BeTrue();
    }

    [Fact]
    public async Task Overwrite_true_replaces_existing_file()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.WriteAllText(destPath, "old content");

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new { path = dir.OutputPath, mode = "copy", overwrite = true }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        string content = File.ReadAllText(destPath);
        content.Should().Be("test content: photo.jpg");
    }

    [Fact]
    public async Task Overwrite_false_throws_when_destination_exists()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.WriteAllText(destPath, "existing content");

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new { path = dir.OutputPath, mode = "copy", overwrite = false }));

        Func<Task> act = () => node.ClaimDestinationAsync(job, TestRunContext.Live());

        (await act.Should().ThrowAsync<IOException>())
            .Where(e => e.Message.StartsWith("FolderOutput: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreserveStructure_places_file_in_matching_subdirectory()
    {
        using var dir = new TempDirectory();
        string sourceBase = Path.Combine(dir.Path, "source");
        string subDir = Path.Combine(sourceBase, "photos", "2024");
        Directory.CreateDirectory(subDir);

        string sourceFile = Path.Combine(subDir, "beach.jpg");
        File.WriteAllText(sourceFile, "image data");

        var job = new FileJob { OriginalPath = sourceFile, CurrentPath = sourceFile, ContentPath = sourceFile };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new
        {
            path = dir.OutputPath,
            mode = "copy",
            preserveStructure = true,
            sourceBasePath = sourceBase
        }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        string expectedPath = Path.Combine(dir.OutputPath, "photos", "2024", "beach.jpg");
        File.Exists(expectedPath).Should().BeTrue();
        job.CurrentPath.Should().Be(expectedPath);
    }

    [Fact]
    public async Task CancellationToken_cancelled_throws_OperationCanceledException()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new { path = dir.OutputPath, mode = "copy" }));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => ClaimAndConsumeAsync(node, job, TestRunContext.Live(), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task NodeLog_updated_after_operation()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("report.txt");

        string sourcePath = Path.Combine(dir.Path, "report.txt");
        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new { path = dir.OutputPath, mode = "copy" }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        job.NodeLog.Should().ContainSingle()
            .Which.Should().Contain("FolderOutput")
            .And.Contain("copy");
    }

    [Fact]
    public async Task Backup_creates_bak_file_before_overwrite()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.WriteAllText(destPath, "original at destination");

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new
        {
            path = dir.OutputPath,
            mode = "copy",
            overwrite = true,
            enableBackup = true,
            backupSuffix = ".bak"
        }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        File.Exists(destPath).Should().BeTrue();
        File.Exists(destPath + ".bak").Should().BeTrue("backup should be created before overwrite");
        File.ReadAllText(destPath + ".bak").Should().Be("original at destination");
    }

    [Fact]
    public async Task Backup_skipped_when_destination_does_not_exist()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new
        {
            path = dir.OutputPath,
            mode = "copy",
            enableBackup = true,
            backupSuffix = ".bak"
        }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.Exists(destPath).Should().BeTrue();
        File.Exists(destPath + ".bak").Should().BeFalse("no backup needed when destination doesn't exist");
    }

    [Fact]
    public async Task Backup_dryrun_logs_but_no_io()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.WriteAllText(destPath, "original");

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new
        {
            path = dir.OutputPath,
            mode = "copy",
            overwrite = true,
            enableBackup = true,
            backupSuffix = ".bak"
        }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Dry());

        File.Exists(destPath + ".bak").Should().BeFalse("dry-run should not create backup");
        job.NodeLog.Should().Contain(s => s.Contains("backup", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Backup_default_suffix_is_bak()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.WriteAllText(destPath, "original");

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new
        {
            path = dir.OutputPath,
            mode = "copy",
            overwrite = true,
            enableBackup = true
        }));

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        File.Exists(destPath + ".bak").Should().BeTrue("default backup suffix should be .bak");
    }

    [Fact]
    public async Task Backup_with_move_mode_creates_backup_before_move()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.WriteAllText(destPath, "original at destination");

        ExecutionResult result = await RunMoveAsync(dir, new
        {
            path = dir.OutputPath,
            mode = "move",
            overwrite = true,
            enableBackup = true,
            backupSuffix = ".bak"
        });

        result.Succeeded.Should().Be(1);
        File.Exists(sourcePath).Should().BeFalse("move should remove source");
        File.Exists(destPath + ".bak").Should().BeTrue("backup should exist");
        File.ReadAllText(destPath + ".bak").Should().Be("original at destination");
    }

    [Fact]
    public void Backup_suffix_with_path_separator_throws()
    {
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        Action act = () => node.Configure(MakeConfig(new
        {
            path = Path.Combine(Path.GetTempPath(), "out"),
            mode = "copy",
            enableBackup = true,
            backupSuffix = "/../evil"
        }));

        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*backupSuffix*");
    }

    [Fact]
    public void Backup_suffix_lone_dot_throws()
    {
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        Action act = () => node.Configure(MakeConfig(new
        {
            path = Path.Combine(Path.GetTempPath(), "out"),
            mode = "copy",
            enableBackup = true,
            backupSuffix = "."
        }));

        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*backupSuffix*");
    }

    [Fact]
    public void Backup_suffix_without_dot_throws()
    {
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        Action act = () => node.Configure(MakeConfig(new
        {
            path = Path.Combine(Path.GetTempPath(), "out"),
            mode = "copy",
            enableBackup = true,
            backupSuffix = "bak"
        }));

        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*backupSuffix*");
    }

    [Fact]
    public async Task Backup_skipped_when_overwrite_is_false()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles("photo.jpg");

        string sourcePath = Path.Combine(dir.Path, "photo.jpg");
        string destPath = Path.Combine(dir.OutputPath, "photo.jpg");
        File.WriteAllText(destPath, "existing content");

        var job = new FileJob { OriginalPath = sourcePath, CurrentPath = sourcePath, ContentPath = sourcePath };

        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(MakeConfig(new
        {
            path = dir.OutputPath,
            mode = "copy",
            overwrite = false,
            enableBackup = true,
            backupSuffix = ".bak"
        }));

        // overwrite=false should throw IOException, but NO backup should be created
        Func<Task> act = () => ClaimAndConsumeAsync(node, job, TestRunContext.Live());
        await act.Should().ThrowAsync<IOException>();
        File.Exists(destPath + ".bak").Should().BeFalse("backup should not be created when overwrite is false");
    }
}
