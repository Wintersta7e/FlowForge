using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Outputs;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>
/// An input file the run leaves alone keeps its bytes and its name, whatever the results of other files are called, and
/// one that is replaced has its own result saved first.
/// </summary>
public class KeptOriginalsTests
{
    private readonly ITestOutputHelper _output;

    public KeptOriginalsTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("copy", false)]
    [InlineData("copy", true)]
    [InlineData("move", false)]
    [InlineData("move", true)]
    public async Task File_a_filter_drops_is_not_replaced(string mode, bool backup)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        PipelineGraph graph = Chain(Input(data), Only("b.txt"), Rename("^b", "a"), InPlace(data, mode, backup));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
        foreach (ExecutionResult result in new[] { forecast.Dry, forecast.Live })
        {
            Job(result, "a.txt").Status.Should().Be(FileJobStatus.Skipped);
            FileJob refused = Job(result, "b.txt");
            refused.Status.Should().Be(FileJobStatus.Failed);
            refused.ErrorMessage.Should().EndWith(Stays("a.txt"));
            refused.PreviewClaim.Should().BeNull("nothing is replaced");
        }
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task Picture_that_does_not_open_is_not_replaced(string mode)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.jpg", "not a picture"));
        TestFileFactory.CreateTestImage(Path.Combine(data, "b.jpg"));
        byte[] photo = await File.ReadAllBytesAsync(Path.Combine(data, "b.jpg"));
        NodeDefinition compress = PipelineBuilder.Node("ImageCompress", new { quality = 80 });
        PipelineGraph graph = Chain(Input(data), compress, PipelineBuilder.Node("RenamePattern", new { pattern = "a{ext}" }), InPlace(data, mode));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Directory.GetFiles(data).Should().HaveCount(2);
        (await File.ReadAllTextAsync(Path.Combine(data, "a.jpg"))).Should().Be("not a picture");
        (await File.ReadAllBytesAsync(Path.Combine(data, "b.jpg"))).Should().Equal(photo);
        forecast.Live.Failed.Should().Be(2);
        Job(forecast.Live, "b.jpg").ErrorMessage.Should().EndWith(Stays("a.jpg"));
    }

    /// <summary>A dry run opens no picture, so it cannot promise that the name of one becomes free.</summary>
    [Theory]
    [InlineData(false, ClaimKind.MayReplace)]
    [InlineData(true, ClaimKind.MayReplaceWithBackup)]
    public async Task Dry_run_leaves_open_whether_a_picture_gives_its_name_up(bool backup, ClaimKind expected)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.png", "not a picture"));
        string other = await FilesAsync(dir, "other", ("b.png", "saved as it is"));
        NodeDefinition pictures = Input(data);
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition away = Rename("^a", "c");
        NodeDefinition unchanged = Input(other);
        NodeDefinition onto = Rename("^b", "a");
        NodeDefinition output = InPlace(data, backup: backup);
        PipelineGraph graph = Graph([pictures, resize, away, unchanged, onto, output], (pictures, resize), (resize, away), (away, output), (unchanged, onto), (onto, output));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Job(forecast.Dry, "b.png").PreviewClaim.Should().Be(expected);
        Job(forecast.Live, "b.png").ErrorMessage.Should().EndWith(Stays("a.png"));
        Contents(data).Should().BeEquivalentTo(["a.png=not a picture"]);
    }

    /// <summary>Whether c.png replaces b.png hangs on b.png replacing a.png, a picture, and is looked at first.</summary>
    [Fact]
    public async Task Dry_run_leaves_the_whole_chain_open_behind_a_picture()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.png", "not a picture"));
        string other = await FilesAsync(dir, "other", ("b.png", "saved as it is"));
        string third = await FilesAsync(dir, "third", ("c.png", "last"));
        NodeDefinition pictures = Input(data);
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition away = Rename("^a", "c");
        NodeDefinition second = Input(other);
        NodeDefinition ontoA = Rename("^b", "a");
        NodeDefinition last = Input(third);
        NodeDefinition ontoB = Rename("^c", "b");
        NodeDefinition toData = InPlace(data);
        NodeDefinition toOther = InPlace(other);
        PipelineGraph graph = Graph(
            [pictures, resize, away, second, ontoA, last, ontoB, toData, toOther],
            (last, ontoB), (ontoB, toOther), (second, ontoA), (ontoA, toData), (pictures, resize), (resize, away), (away, toData));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Job(forecast.Dry, "c.png").PreviewClaim.Should().Be(ClaimKind.MayReplace);
        Job(forecast.Live, "c.png").ErrorMessage.Should().EndWith(Stays("b.png"));
        Contents(other).Should().BeEquivalentTo(["b.png=saved as it is"]);
    }

    /// <summary>The copy of a.txt is saved elsewhere, but its other result is refused there, so a.txt still counts.</summary>
    [Fact]
    public async Task File_with_one_failed_result_of_two_is_not_replaced()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        string full = await FilesAsync(dir, "full", ("a.txt", "another file"));
        NodeDefinition source = Input(data);
        NodeDefinition onlyA = Only("a.txt");
        NodeDefinition onlyB = Only("b.txt");
        NodeDefinition rename = Rename("^b", "a");
        NodeDefinition saved = Output(Path.Combine(dir.Path, "saved"));
        NodeDefinition refusing = Output(full);
        NodeDefinition replacing = InPlace(data);
        PipelineGraph graph = Graph(
            [source, onlyA, onlyB, rename, saved, refusing, replacing],
            (source, onlyA), (onlyA, saved), (onlyA, refusing), (source, onlyB), (onlyB, rename), (rename, replacing));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
        forecast.Dry.Jobs.Concat(forecast.Live.Jobs).Count(j => j.ErrorMessage?.EndsWith(Stays("a.txt"), StringComparison.Ordinal) == true).Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Second_output_that_saves_the_file_lets_its_name_go(bool alreadyThere)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        string saved = await FilesAsync(dir, "saved", alreadyThere ? [("a.txt", "A")] : []);
        NodeDefinition source = Input(data);
        NodeDefinition onlyB = Only("b.txt");
        NodeDefinition rename = Rename("^b", "a");
        NodeDefinition saving = Output(saved);
        NodeDefinition replacing = InPlace(data);
        PipelineGraph graph = Graph([source, onlyB, rename, saving, replacing], (source, saving), (source, onlyB), (onlyB, rename), (rename, replacing));

        await CompareAsync(dir, graph);

        // A file found already there was not saved by this run, so nothing of it is given up.
        Contents(data).Should().BeEquivalentTo([alreadyThere ? "a.txt=A" : "a.txt=from b", "b.txt=from b"]);
        Contents(saved).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
    }

    /// <summary>The disk cannot say which file a link to itself is, so the file stays, and no other file with it.</summary>
    [Fact]
    public async Task Input_the_disk_cannot_resolve_stays_and_is_no_other_file()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"));
        string loop = Path.Combine(data, "loop.txt");
        LinkFactory.CreateFileSymlink(loop, loop);
        var counter = new LineageCounter(new DestinationRegistry(), dryRun: false);
        var job = new FileJob { OriginalPath = loop, CurrentPath = loop };
        counter.AddOriginal(job);
        counter.AddDelivery(job, new DestinationClaim(Path.Combine(data, "b.txt"), ClaimKind.New, BackupPath: null));

        counter.StayOf(counter.OriginalNamed(loop)!).Should().Be(Stay.Certain);
        counter.OriginalNamed(Path.Combine(data, "a.txt")).Should().BeNull();
    }

    /// <summary>b.txt may not take the place of a.txt, so it stays too, and c.txt may not take its place either.</summary>
    [Fact]
    public async Task Refused_file_stays_and_is_not_replaced_either()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"), ("c.txt", "from c, longer"));
        PipelineGraph graph = Chain(
            Input(data),
            PipelineBuilder.Node("Filter", new { conditions = new[] { new { field = "size", @operator = "greaterthan", value = "1" } } }),
            Rename("^b", "a"),
            Rename("^c", "b"),
            InPlace(data, "move"));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=from c, longer"]);
        Job(forecast.Dry, "c.txt").ErrorMessage.Should().EndWith(Stays("b.txt"));
        Job(forecast.Live, "c.txt").ErrorMessage.Should().EndWith(Stays("b.txt"));
    }

    /// <summary>The output folder is the input folder under another path, so no two paths of the run are spelled alike.</summary>
    [Fact]
    public async Task Dropped_file_reached_through_a_link_is_not_replaced()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        string alias = Path.Combine(dir.Path, "alias");
        await LinkFactory.CreateDirectoryLinkAsync(alias, data);
        PipelineGraph graph = Chain(Input(alias), Only("b.txt"), Rename("^b", "a"), InPlace(data));

        await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
    }

    /// <summary>The full-size copy cannot be saved, so the small picture may not take the place of the only full-size one.</summary>
    [Fact]
    public async Task Own_result_does_not_replace_a_file_whose_other_result_failed()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data");
        string photo = Path.Combine(data, "a.png");
        TestFileFactory.CreateTestPng(photo, 200, 200);
        byte[] before = await File.ReadAllBytesAsync(photo);
        string archive = await FilesAsync(dir, "archive", ("a.png", "another file"));
        NodeDefinition source = Input(data);
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition archiving = Output(archive);
        NodeDefinition replacing = InPlace(data);

        await CompareAsync(dir, Graph([source, resize, archiving, replacing], (source, archiving), (source, resize), (resize, replacing)));

        (await File.ReadAllBytesAsync(photo)).Should().Equal(before);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task File_whose_own_delivery_fails_later_is_not_replaced(int maxConcurrency)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"), ("c.txt", "longer than both"));
        PipelineGraph graph = Chain(Input(data), Rename("^c", "d"), Rename("^b", "c"), Rename("^a", "b"), InPlace(data, "move"));

        ExecutionResult result = await RunAsync(dir, graph, job => job.OriginalPath.EndsWith("b.txt", StringComparison.Ordinal) ? throw new IOException("no room") : false, maxConcurrency);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=longer than both", "d.txt=longer than both"]);
        Job(result, "a.txt").ErrorMessage.Should().EndWith(Stays("b.txt"));
        Job(result, "b.txt").ErrorMessage.Should().EndWith("no room");
        Job(result, "c.txt").Status.Should().Be(FileJobStatus.Succeeded);
    }

    /// <summary>The run is cancelled between the delivery of b.txt and the one that takes its name.</summary>
    [Fact]
    public async Task Cancel_between_two_deliveries_loses_no_file()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        PipelineGraph graph = Chain(Input(data), Rename("^b", "c"), Rename("^a", "b"), InPlace(data));

        await CancelBeforeAsync(dir, graph, delivery: 1);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=from b"]);
    }

    [Theory]
    [InlineData("copy", false, false)]
    [InlineData("move", false, false)]
    [InlineData("move", true, false)]
    [InlineData("move", false, true)]
    public async Task Names_that_go_round_are_all_exchanged(string mode, bool backup, bool noHardLinks)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        var stamp = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(data, "a.txt"), stamp);

        ExecutionResult result = await RunAsync(dir, Round(data, mode, backup), _ => false, linkOriginal: noHardLinks ? (_, _) => false : null);

        result.Succeeded.Should().Be(3);
        string[] rotated = ["a.txt=third file", "b.txt=A", "c.txt=from b"];
        string[] backups = ["a.txt.bak=A", "b.txt.bak=from b", "c.txt.bak=third file"];
        Contents(data).Should().BeEquivalentTo(backup ? [.. rotated, .. backups] : rotated);
        File.GetLastWriteTimeUtc(Path.Combine(data, "b.txt")).Should().Be(stamp);
        Directory.Exists(dir.StagingRoot).Should().BeFalse("the next run empties that folder, so no original may depend on it");
    }

    /// <summary>One of three files that trade names cannot be saved, or the run is cancelled there: all are put back.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task Names_that_go_round_are_put_back_when_one_file_is_not_saved(int delivery, bool cancelled)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        PipelineGraph graph = Round(data, "move");
        if (cancelled)
        {
            await CancelBeforeAsync(dir, graph, delivery);
        }
        else
        {
            int deliveries = 0;
            ExecutionResult result = await RunAsync(dir, graph, _ => deliveries++ == delivery ? throw new IOException("no room") : false);
            result.Failed.Should().Be(3);
            result.Jobs.Count(j => j.ErrorMessage!.EndsWith("no room", StringComparison.Ordinal)).Should().Be(1);
            result.Jobs.Count(j => j.ErrorMessage!.EndsWith("so every one of them stays as it was.", StringComparison.Ordinal)).Should().Be(2);
        }

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=third file"]);
    }

    /// <summary>While names go round, the bytes of every file are in the folder, also if the run ends there and then.</summary>
    [Fact]
    public async Task Names_that_go_round_leave_every_file_in_the_folder_at_every_step()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        var missing = new List<string>();

        await RunAsync(dir, Round(data, "copy"), _ =>
        {
            string[] there = [.. Directory.GetFiles(data).Select(File.ReadAllText)];
            missing.AddRange(new[] { "A", "from b", "third file" }.Except(there, StringComparer.Ordinal));
            return false;
        });

        missing.Should().BeEmpty();
    }

    [Fact]
    public async Task Names_that_go_round_stay_when_no_copy_can_be_kept()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);

        ExecutionResult result = await RunAsync(dir, Round(data, "move"), _ => false, linkOriginal: (_, _) => false, createCopy: _ => throw new IOException("no copy today"));

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=third file"]);
        result.Failed.Should().Be(3);
        result.Jobs.Should().ContainSingle(j => j.ErrorMessage!.Contains("no copy today", StringComparison.Ordinal));
    }

    /// <summary>Something else has the name by the time the file is to be put back; its bytes stay under the other name.</summary>
    [Fact]
    public async Task Original_that_cannot_be_put_back_is_named()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        int deliveries = 0;

        ExecutionResult result = await RunAsync(dir, Round(data, "copy"), _ =>
        {
            if (deliveries++ == 0)
            {
                return false;
            }

            string taken = Path.Combine(data, "b.txt");
            File.Delete(taken);
            Directory.CreateDirectory(Path.Combine(taken, "in the way"));
            throw new IOException("no room");
        });

        string kept = Directory.GetFiles(data, "b.txt.*").Should().ContainSingle().Subject;
        (await File.ReadAllTextAsync(kept)).Should().Be("from b");
        Job(result, "b.txt").ErrorMessage.Should().Contain($"'{kept}'");
        (await File.ReadAllTextAsync(Path.Combine(data, "a.txt"))).Should().Be("A");
        (await File.ReadAllTextAsync(Path.Combine(data, "c.txt"))).Should().Be("third file");
    }

    /// <summary>The name of a file goes only once its own result is on the disk, not merely handed to the system.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Copies_wait_for_the_disk_when_an_input_is_replaced(bool replaced)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        PipelineGraph graph = Chain(Input(data), Rename("^b", "c"), Rename("^a", replaced ? "b" : "d"), InPlace(data));
        int flushed = 0;

        await RunAsync(dir, graph, _ => false, onFlush: () => Interlocked.Increment(ref flushed));

        flushed.Should().Be(replaced ? 2 : 0);
    }

    private static string Stays(string name) => $"'{name}' is a file of this run that stays where it is, so it was not replaced.";

    private static FileJob Job(ExecutionResult result, string original) =>
        result.Jobs.Should().ContainSingle(j => string.Equals(Path.GetFileName(j.OriginalPath), original, StringComparison.Ordinal)).Subject;

    private static IEnumerable<string> Contents(string folder) =>
        Directory.GetFiles(folder).Select(path => $"{Path.GetFileName(path)}={File.ReadAllText(path)}");

    private static Task<string> RoundAsync(TempDirectory dir) => FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"), ("c.txt", "third file"));

    /// <summary>a.txt becomes b.txt, b.txt becomes c.txt and c.txt becomes a.txt.</summary>
    private static PipelineGraph Round(string data, string mode, bool backup = false) =>
        Chain(Input(data), Rename("^c", "x"), Rename("^b", "c"), Rename("^a", "b"), Rename("^x", "a"), InPlace(data, mode, backup));

    private static async Task<string> FilesAsync(TempDirectory dir, string folder, params (string Name, string Content)[] files)
    {
        string path = Directory.CreateDirectory(Path.Combine(dir.Path, folder)).FullName;
        foreach ((string name, string content) in files)
        {
            await File.WriteAllTextAsync(Path.Combine(path, name), content);
        }

        return path;
    }

    private static NodeDefinition Input(string path) => PipelineBuilder.Node("FolderInput", new { path });

    private static NodeDefinition Output(string path) => PipelineBuilder.Node("FolderOutput", new { path });

    private static NodeDefinition InPlace(string path, string mode = "copy", bool backup = false) =>
        PipelineBuilder.Node("FolderOutput", new { path, mode, overwrite = true, enableBackup = backup });

    private static NodeDefinition Only(string name) =>
        PipelineBuilder.Node("Filter", new { conditions = new[] { new { field = "filename", @operator = "equals", value = name } } });

    private static NodeDefinition Rename(string pattern, string replacement) => PipelineBuilder.Node("RenameRegex", new { pattern, replacement });

    private static PipelineGraph Chain(params NodeDefinition[] nodes) => Graph(nodes, [.. nodes.Zip(nodes.Skip(1))]);

    private static PipelineGraph Graph(NodeDefinition[] nodes, params (NodeDefinition From, NodeDefinition To)[] wires) => new()
    {
        Nodes = [.. nodes],
        Connections = [.. wires.Select(wire => new Connection { FromNode = wire.From.Id, ToNode = wire.To.Id })],
    };

    private async Task<OriginalsForecast> CompareAsync(TempDirectory dir, PipelineGraph graph)
    {
        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot);
        foreach (FileJob job in forecast.Dry.Jobs.Concat(forecast.Live.Jobs))
        {
            _output.WriteLine($"{Path.GetFileName(job.OriginalPath)} {job.Status} {job.FileName} {job.PreviewClaim} {job.PreviewMarker} {job.ErrorMessage}");
        }

        forecast.Contradictions().Should().BeEmpty();
        return forecast;
    }

    private async Task<ExecutionResult> RunAsync(
        TempDirectory dir,
        PipelineGraph graph,
        Func<FileJob, bool> beforeDelivery,
        int maxConcurrency = 1,
        Func<string, string, bool>? linkOriginal = null,
        Func<string, Stream>? createCopy = null,
        Action? onFlush = null,
        CancellationToken ct = default)
    {
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register("FolderOutput", () => new WatchedOutput(beforeDelivery, onFlush), "Folder Output", NodeCategory.Output, () => FolderOutputNode.ConfigSchema);
        var usual = new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance);
        var runner = new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, maxConcurrency, dir.StagingRoot)
        {
            LinkOriginal = linkOriginal ?? usual.LinkOriginal,
            CreateKeptCopy = createCopy ?? usual.CreateKeptCopy,
        };
        ExecutionResult result = await runner.RunAsync(graph, ct: ct);
        foreach (FileJob job in result.Jobs)
        {
            _output.WriteLine($"{Path.GetFileName(job.OriginalPath)} {job.Status} {job.FileName} {job.ErrorMessage}");
        }

        return result;
    }

    private async Task CancelBeforeAsync(TempDirectory dir, PipelineGraph graph, int delivery)
    {
        using var cancel = new CancellationTokenSource();
        int deliveries = 0;
        Func<Task> run = () => RunAsync(
            dir,
            graph,
            _ =>
            {
                if (deliveries++ == delivery)
                {
                    cancel.Cancel();
                }

                return false;
            },
            ct: cancel.Token);
        await run.Should().ThrowAsync<OperationCanceledException>();
        deliveries.Should().Be(delivery + 1);
    }

    /// <summary>A Folder Output that calls back before each delivery, which the callback may fail or cancel.</summary>
    private sealed class WatchedOutput(Func<FileJob, bool> beforeDelivery, Action? onFlush) : IOutputNode
    {
        private readonly FolderOutputNode _inner = new(NullLogger<FolderOutputNode>.Instance) { FlushToDisk = _ => onFlush?.Invoke() };

        public string TypeKey => _inner.TypeKey;

        public bool MovesOriginals => _inner.MovesOriginals;

        public string? ReplacesFilesIn => _inner.ReplacesFilesIn;

        public void Configure(IDictionary<string, JsonElement> config) => _inner.Configure(config);

        public Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default) =>
            _inner.ClaimDestinationAsync(job, context, ct);

        public Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default)
        {
            beforeDelivery(job);
            return _inner.ConsumeAsync(job, claim, context, ct);
        }
    }
}
