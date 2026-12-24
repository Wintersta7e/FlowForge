using System.Globalization;
using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>The staging folder is named when a run makes it, asked for room before the first step, and named when it runs full.</summary>
public class StagingSpaceTests
{
    private const long Megabyte = 1024 * 1024;

    private readonly LogLines<PipelineRunner> _log = new();
    private readonly ITestOutputHelper _output;

    public StagingSpaceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Run_names_its_staging_folder_once()
    {
        using var dir = new TempDirectory();
        CreatePhotos(dir, ("a.jpg", 1), ("b.jpg", 1));

        ExecutionResult result = await RunAsync(dir, Linear(dir, Convert()), free: _ => null);

        result.Succeeded.Should().Be(2);
        string line = _log.All.Should().ContainSingle(l => l.Text.Contains(dir.StagingRoot, StringComparison.Ordinal), Lines()).Subject.Text;
        line.Should().StartWith($"This run keeps working copies in the staging folder '{dir.StagingRoot}{Path.DirectorySeparatorChar}")
            .And.EndWith("' and deletes the folder when it ends.");
    }

    [Theory]
    [InlineData("ImageConvert", true)]
    [InlineData("RenameAddAffix", false)]
    public async Task Run_that_stages_nothing_neither_names_the_folder_nor_asks_for_room(string step, bool dryRun)
    {
        using var dir = new TempDirectory();
        CreatePhotos(dir, ("a.jpg", 1));
        int asked = 0;
        NodeDefinition transform = string.Equals(step, "ImageConvert", StringComparison.Ordinal) ? Convert() : Rename();

        ExecutionResult result = await RunAsync(
            dir,
            Linear(dir, transform),
            free: _ =>
            {
                asked++;
                return 0;
            },
            dryRun: dryRun);

        result.Succeeded.Should().Be(1);
        asked.Should().Be(0);
        _log.All.Should().NotContain(l => l.Text.Contains("staging", StringComparison.OrdinalIgnoreCase), Lines());
    }

    [Fact]
    public async Task Too_little_room_warns_with_the_files_of_the_image_branch_only()
    {
        using var dir = new TempDirectory();
        CreatePhotos(dir, ("a.jpg", 2), ("b.jpg", 1));
        NodeDefinition source = Source(dir);
        NodeDefinition convert = Convert();
        NodeDefinition rename = Rename();
        NodeDefinition pictures = Output(Path.Combine(dir.OutputPath, "png"));
        NodeDefinition plain = Output(Path.Combine(dir.OutputPath, "plain"));
        var asked = new List<string>();

        ExecutionResult result = await RunAsync(
            dir,
            Graph([source, convert, rename, pictures, plain], (source, convert), (convert, pictures), (source, rename), (rename, plain)),
            free: path =>
            {
                asked.Add(path);
                return (3 * Megabyte) - 1;
            });

        result.Succeeded.Should().Be(4, "too little room only warns");
        asked.Should().Equal(dir.StagingRoot);
        _log.Warnings.Should().Equal(
            $"This run may need up to 3 MB for working copies in the staging folder '{dir.StagingRoot}', and its drive has 2.9 MB free. "
            + "The run goes on; a file that finds no room there fails and is not saved.");
    }

    [Fact]
    public async Task Just_enough_room_is_silent()
    {
        using var dir = new TempDirectory();
        CreatePhotos(dir, ("a.jpg", 2), ("b.jpg", 1));

        await RunAsync(dir, Linear(dir, Convert()), free: _ => 3 * Megabyte);

        _log.Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// One picture of 1 MB: two steps in a row hold one copy of it, two branches one each, and a branch that delivers
    /// the resized picture beside one that converts it further holds both.
    /// </summary>
    [Theory]
    [InlineData("in a row", 1)]
    [InlineData("side by side", 2)]
    [InlineData("forked after the first", 2)]
    public async Task Room_is_counted_once_for_every_copy_that_lives_to_the_end(string shape, int copies)
    {
        using var dir = new TempDirectory();
        CreatePhotos(dir, ("a.jpg", 1));
        NodeDefinition source = Source(dir);
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 40 });
        NodeDefinition convert = Convert();
        NodeDefinition first = Output(Path.Combine(dir.OutputPath, "first"));
        NodeDefinition second = Output(Path.Combine(dir.OutputPath, "second"));
        PipelineGraph graph = shape switch
        {
            "in a row" => Graph([source, resize, convert, first], (source, resize), (resize, convert), (convert, first)),
            "side by side" => Graph([source, resize, convert, first, second], (source, resize), (source, convert), (resize, first), (convert, second)),
            _ => Graph([source, resize, convert, first, second], (source, resize), (resize, convert), (resize, first), (convert, second)),
        };

        await RunAsync(dir, graph, free: _ => 0);

        _log.Warnings.Should().ContainSingle().Which.Should().Contain($"up to {copies.ToString(CultureInfo.InvariantCulture)} MB");
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Files_that_may_be_overwritten_in_place_count_only_with_overwrite_on(bool overwrite, int warnings)
    {
        using var dir = new TempDirectory();
        string data = Directory.CreateDirectory(Path.Combine(dir.Path, "data")).FullName;
        CreateFile(Path.Combine(data, "a.txt"), 1);
        CreateFile(Path.Combine(data, "b.txt"), 2);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = data })
            .AddTransform("RenameAddAffix", new { prefix = "new-" })
            .AddOutput("FolderOutput", new { path = data, overwrite })
            .Build();

        ExecutionResult result = await RunAsync(dir, graph, free: _ => 0);

        result.Succeeded.Should().Be(2);
        _log.Warnings.Should().HaveCount(warnings, Lines());
        _log.Warnings.Should().AllSatisfy(w => w.Should().Contain("up to 3 MB"));
    }

    [Fact]
    public async Task File_found_by_two_sources_is_kept_aside_once()
    {
        using var dir = new TempDirectory();
        string data = Directory.CreateDirectory(Path.Combine(dir.Path, "data")).FullName;
        CreateFile(Path.Combine(data, "a.txt"), 1);
        NodeDefinition first = PipelineBuilder.Node("FolderInput", new { path = data });
        NodeDefinition second = PipelineBuilder.Node("FolderInput", new { path = data });
        NodeDefinition rename = Rename();
        NodeDefinition output = PipelineBuilder.Node("FolderOutput", new { path = data, overwrite = true });

        await RunAsync(dir, Graph([first, second, rename, output], (first, rename), (second, rename), (rename, output)), free: _ => 0);

        _log.Warnings.Should().ContainSingle().Which.Should().Contain("up to 1 MB");
    }

    [Fact]
    public async Task Picture_too_large_for_the_image_steps_is_not_counted()
    {
        using var dir = new TempDirectory();
        CreateFile(Path.Combine(dir.Path, "small.jpg"), 1);
        await using (FileStream film = File.Create(Path.Combine(dir.Path, "film.jpg")))
        {
            film.SetLength((500 * Megabyte) + 1);
        }

        ExecutionResult result = await RunAsync(dir, Linear(dir, Convert()), free: _ => 0);

        result.Failed.Should().Be(2);
        _log.Warnings.Should().ContainSingle(w => w.Contains("staging folder", StringComparison.Ordinal), Lines()).Which.Should().Contain("up to 1 MB");
    }

    [Theory]
    [InlineData("no answer")]
    [InlineData("missing folder")]
    [InlineData("not a drive")]
    [InlineData("refused")]
    [InlineData("anything else")]
    public async Task Room_nobody_can_tell_is_silent_and_never_ends_the_run(string answer)
    {
        using var dir = new TempDirectory();
        CreatePhotos(dir, ("a.jpg", 1));

        ExecutionResult result = await RunAsync(
            dir,
            Linear(dir, Convert()),
            free: _ => answer switch
            {
                "no answer" => null,
                "missing folder" => throw new DriveNotFoundException("no such drive"),
                "not a drive" => throw new ArgumentException("not a drive letter", nameof(answer)),
                "refused" => throw new UnauthorizedAccessException("refused"),
                _ => throw new InvalidOperationException("broken"),
            });

        result.Succeeded.Should().Be(1);
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Free_room_is_that_of_the_nearest_folder_that_exists()
    {
        using var dir = new TempDirectory();
        string missing = Path.Combine(dir.Path, "not", "there", "yet");

        long? free = StagingSpace.Free(missing);

        _output.WriteLine($"[space] free={free}");
        free.Should().BePositive();
        Directory.Exists(Path.Combine(dir.Path, "not")).Should().BeFalse();
    }

    [Fact]
    public async Task Move_keeps_the_original_of_a_picture_the_full_drive_had_no_room_for()
    {
        using var dir = new TempDirectory();
        CreatePhotos(dir, ("a.jpg", 1), ("b.jpg", 1), ("c.jpg", 1));
        byte[] original = await File.ReadAllBytesAsync(Path.Combine(dir.Path, "b.jpg"));
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(FullDriveNode.RegisteredTypeKey, () => new FullDriveNode("b.jpg"), "Full Drive", NodeCategory.Transform, () => []);

        ExecutionResult result = await RunAsync(
            dir, Linear(dir, PipelineBuilder.Node(FullDriveNode.RegisteredTypeKey, new { }), mode: "move"), free: _ => null, registry: registry);

        FileJob failed = result.Jobs.Should().ContainSingle(j => j.Status == FileJobStatus.Failed).Subject;
        _output.WriteLine($"[full] {failed.ErrorMessage}");
        failed.FileName.Should().Be("b.jpg");
        failed.ErrorMessage.Should().Be(
            $"The staging folder '{dir.StagingRoot}' has no room left, so this file was not saved. Free some space on its drive and run again.");
        result.Succeeded.Should().Be(2);
        Directory.GetFiles(dir.Path).Select(Path.GetFileName).Should().Equal("b.jpg");
        (await File.ReadAllBytesAsync(Path.Combine(dir.Path, "b.jpg"))).Should().Equal(original);
        dir.OutputFiles.Should().BeEquivalentTo("a.jpg", "c.jpg");
    }

    [Fact]
    public async Task Move_in_place_keeps_every_file_when_the_copy_kept_aside_finds_no_room()
    {
        using var dir = new TempDirectory();
        string data = Directory.CreateDirectory(Path.Combine(dir.Path, "data")).FullName;
        await File.WriteAllTextAsync(Path.Combine(data, "002.txt"), "TWO");
        await File.WriteAllTextAsync(Path.Combine(data, "a.txt"), "AAA");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = data })
            .AddTransform("Sort", new { field = "filename", direction = "asc" })
            .AddTransform("RenamePattern", new { pattern = "{counter:000}{ext}", startIndex = 1 })
            .AddOutput("FolderOutput", new { path = data, mode = "move", overwrite = true })
            .Build();
        string? partial = null;
        bool? partialLeft = null;
        var progress = new SynchronousProgress(e => partialLeft ??= e is FileProcessed ? File.Exists(partial) : null);
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), _log, maxConcurrency: 2, stagingRoot: dir.StagingRoot)
        {
            CreateStagedCopy = path =>
            {
                partial = path;
                return new FullDriveStream(path);
            },
        };

        ExecutionResult result = await runner.RunAsync(graph, progress: progress);

        FileJob failed = result.Jobs.Should().ContainSingle(j => j.Status == FileJobStatus.Failed).Subject;
        _output.WriteLine($"[full] {failed.ErrorMessage}");
        string kept = Path.Combine(data, "002.txt");
        string refused = Path.Combine(data, "a.txt");
        failed.OriginalPath.Should().Be(refused);
        failed.ErrorMessage.Should().Be(
            $"Output 'FolderOutput' failed: The staging folder '{dir.StagingRoot}' has no room left, so this file was not saved. Free some space on its drive and run again. "
            + $"The folder was to keep a copy of '{kept}', which this run still reads and '{refused}' would overwrite.");
        result.Succeeded.Should().Be(1);
        (await File.ReadAllTextAsync(refused)).Should().Be("AAA");
        (await File.ReadAllTextAsync(kept)).Should().Be("TWO");
        (await File.ReadAllTextAsync(Path.Combine(data, "001.txt"))).Should().Be("TWO");
        Directory.GetFiles(data).Should().HaveCount(3);
        partialLeft.Should().BeFalse("a half-written copy would keep the full drive full for the files that follow");
    }

    [Fact]
    public async Task System_error_of_a_full_drive_is_known_and_others_are_not()
    {
        StagingSpace.IsFull(new IOException("full", FullDriveStream.SystemCode)).Should().BeTrue();
        StagingSpace.IsFull(new IOException("some other trouble")).Should().BeFalse();
        StagingSpace.IsFull(new UnauthorizedAccessException()).Should().BeFalse();
        if (OperatingSystem.IsLinux())
        {
            Func<Task> write = () => File.WriteAllBytesAsync("/dev/full", [1]);
            IOException real = (await write.Should().ThrowAsync<IOException>()).Which;
            StagingSpace.IsFull(real).Should().BeTrue("{0} is what the system says: {1}", real.HResult, real.Message);
        }
    }

    private static NodeDefinition Source(TempDirectory dir) => PipelineBuilder.Node("FolderInput", new { path = dir.Path, filter = "*.jpg" });

    private static NodeDefinition Convert() => PipelineBuilder.Node("ImageConvert", new { format = "png" });

    private static NodeDefinition Rename() => PipelineBuilder.Node("RenameAddAffix", new { prefix = "new-" });

    private static NodeDefinition Output(string path, string mode = "copy") => PipelineBuilder.Node("FolderOutput", new { path, mode });

    private static PipelineGraph Linear(TempDirectory dir, NodeDefinition transform, string mode = "copy")
    {
        NodeDefinition source = Source(dir);
        NodeDefinition output = Output(dir.OutputPath, mode);
        return Graph([source, transform, output], (source, transform), (transform, output));
    }

    private static PipelineGraph Graph(NodeDefinition[] nodes, params (NodeDefinition From, NodeDefinition To)[] pipes)
    {
        var graph = new PipelineGraph { Name = "Staging" };
        foreach (NodeDefinition node in nodes)
        {
            graph.Nodes.Add(node);
        }

        foreach ((NodeDefinition from, NodeDefinition to) in pipes)
        {
            graph.Connections.Add(new Connection { FromNode = from.Id, ToNode = to.Id });
        }

        return graph;
    }

    /// <summary>Pictures that open, filled up behind their last byte to a size a test can add up.</summary>
    private static void CreatePhotos(TempDirectory dir, params (string Name, int Megabytes)[] photos)
    {
        foreach ((string name, int megabytes) in photos)
        {
            string path = Path.Combine(dir.Path, name);
            TestFileFactory.CreateTestImage(path);
            CreateFile(path, megabytes);
        }
    }

    private static void CreateFile(string path, int megabytes)
    {
        using FileStream file = File.Open(path, FileMode.OpenOrCreate);
        file.SetLength(megabytes * Megabyte);
    }

    private Task<ExecutionResult> RunAsync(
        TempDirectory dir, PipelineGraph graph, Func<string, long?> free, bool dryRun = false, NodeRegistry? registry = null)
    {
        var runner = new PipelineRunner(registry ?? NodeRegistry.CreateDefault(NullLoggerFactory.Instance), _log, maxConcurrency: 2, stagingRoot: dir.StagingRoot)
        {
            FreeSpace = free,
        };
        return runner.RunAsync(graph, dryRun);
    }

    private string Lines() => string.Join(" | ", _log.All.Select(l => $"{l.Level}: {l.Text}"));

    private sealed class SynchronousProgress(Action<PipelineProgressEvent> report) : IProgress<PipelineProgressEvent>
    {
        public void Report(PipelineProgressEvent value) => report(value);
    }

    /// <summary>A file on a drive with room for four bytes.</summary>
    private sealed class FullDriveStream(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, useAsync: true)
    {
        /// <summary>What the system reports: ERROR_DISK_FULL on Windows, ENOSPC elsewhere.</summary>
        public static readonly int SystemCode = OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteAsync(buffer[..Math.Min(4, buffer.Length)], cancellationToken);
            throw new IOException("No space left on device", SystemCode);
        }
    }

    /// <summary>Stages every file as an image step does, and finds the drive full halfway through one of them.</summary>
    private sealed class FullDriveNode(string victim) : ITransformNode
    {
        public const string RegisteredTypeKey = "FullDrive";

        public string TypeKey => RegisteredTypeKey;

        public void Configure(IDictionary<string, JsonElement> config)
        {
        }

        public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
        {
            string staged = context.NewStagingPath(job.Extension);
            await using (Stream copy = string.Equals(job.FileName, victim, StringComparison.Ordinal) ? new FullDriveStream(staged) : File.Create(staged))
            {
                await copy.WriteAsync(await File.ReadAllBytesAsync(job.ContentPath, ct), ct);
            }

            context.SetContent(job, staged);
            return [job];
        }
    }
}
