using System.Text.Json;
using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Outputs;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SixLabors.ImageSharp;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>What a run does with files an earlier run already put in place: nothing, once it has compared their bytes.</summary>
public partial class SecondRunTests
{
    private static readonly string[] NumberedRows = ["sample/batch-sequential-rename", "template/batch-sequential-rename"];

    private readonly ITestOutputHelper _output;

    public SecondRunTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [MemberData(nameof(PreviewPipelineRows.SamplesAndTemplates), MemberType = typeof(PreviewPipelineRows))]
    public async Task Running_a_shipped_pipeline_twice_changes_nothing(string row)
    {
        using var dir = new TempDirectory();
        (string input, string output) = CreatePictures(dir);
        PipelineGraph graph = await PreviewPipelineRows.LoadAsync(row, Path.GetDirectoryName(input)!);

        ExecutionResult first = await CreateRunner(dir).RunAsync(graph);
        var inputBefore = TreeSnapshot.Take(input);
        var outputBefore = TreeSnapshot.Take(output);
        ExecutionResult second = await CreateRunner(dir).RunAsync(graph);

        _output.WriteLine($"[twice] {row}: delivered={first.Succeeded} then {Counts(second)}");
        first.Succeeded.Should().BePositive("the first run must deliver something to find again");
        first.Failed.Should().Be(0, Errors(first));
        second.AlreadyThere.Should().Be(first.Succeeded, Errors(second));
        second.Succeeded.Should().Be(0);
        second.Failed.Should().Be(0, Errors(second));
        TreeSnapshot.AssertUnchanged(outputBefore, TreeSnapshot.Take(output), _output, "output");
        TreeSnapshot.AssertUnchanged(inputBefore, TreeSnapshot.Take(input), _output, "input");
    }

    [Fact]
    public async Task Shipped_pipelines_that_number_files_cannot_be_topped_up()
    {
        var numbered = new List<string>();
        foreach (string row in PreviewPipelineRows.Names())
        {
            using var dir = new TempDirectory();
            (string input, string output) = CreatePictures(dir);
            PipelineGraph graph = await PreviewPipelineRows.LoadAsync(row, Path.GetDirectoryName(input)!);
            if (!graph.Nodes.Any(n => n.Config.Values.Any(v => NameFromTheRun().IsMatch(v.GetRawText()))))
            {
                continue;
            }

            numbered.Add(row);
            ExecutionResult first = await CreateRunner(dir).RunAsync(graph);
            Dictionary<string, byte[]> before = Read(output);
            TestFileFactory.CreatePhoto(Path.Combine(input, "a-new-one.jpg"), 120, 80, seed: 5);
            ExecutionResult second = await CreateRunner(dir).RunAsync(graph);

            _output.WriteLine($"[numbered] {row}: delivered={first.Succeeded}, then one file added in front: {Counts(second)}");
            second.Failed.Should().BePositive("a file now has the number another one had before");
            second.AlreadyThere.Should().Be(0);
            Dictionary<string, byte[]> after = Read(output);
            before.Should().NotBeEmpty();
            before.Should().OnlyContain(file => after[file.Key].SequenceEqual(file.Value), "a conflict replaces nothing");
        }

        numbered.Should().Equal(NumberedRows, "a shipped pipeline that names files by number or by today's date is listed here");
    }

    [Fact]
    public async Task Only_what_changed_between_two_runs_is_delivered_or_reported()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        await WriteAsync(input, "a.txt", "b.txt", "c.txt", "d.txt", "e.txt", "f.txt");
        PipelineGraph graph = Graph(input, new { path = dir.OutputPath });
        await CreateRunner(dir).RunAsync(graph);
        await File.WriteAllTextAsync(Path.Combine(input, "z.txt"), "added");
        await File.WriteAllTextAsync(Path.Combine(input, "c.txt"), "edited, and longer than before");
        File.Delete(Path.Combine(dir.OutputPath, "b.txt"));
        Dictionary<string, byte[]> before = Read(dir.OutputPath);

        ExecutionResult second = await CreateRunner(dir).RunAsync(graph);

        Dictionary<string, byte[]> after = Read(dir.OutputPath);
        _output.WriteLine($"[changed] {Counts(second)} files-before={before.Count} files-after={after.Count} error='{Errors(second)}'");
        second.AlreadyThere.Should().Be(4);
        second.Jobs.Where(j => j.Status == FileJobStatus.Succeeded).Select(j => j.FileName).Should().BeEquivalentTo("b.txt", "z.txt");
        FileJob conflict = second.Jobs.Should().ContainSingle(j => j.Status == FileJobStatus.Failed).Subject;
        conflict.ErrorMessage.Should().Contain("c.txt").And.Contain("differs").And.NotContain("\n");
        before.Should().HaveCount(5).And.OnlyContain(file => after[file.Key].SequenceEqual(file.Value));
        after.Keys.Should().BeEquivalentTo("a.txt", "b.txt", "c.txt", "d.txt", "e.txt", "f.txt", "z.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Files_that_clashed_find_the_names_they_were_given(bool overwrite)
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        foreach (string folder in new[] { "s1", "s2", "s3" })
        {
            await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(input, folder)).FullName, "x.txt"), folder);
        }

        PipelineGraph graph = Graph(input, new { path = dir.OutputPath, overwrite }, recursive: true);
        await CreateRunner(dir).RunAsync(graph);
        var before = TreeSnapshot.Take(dir.OutputPath);

        ExecutionResult second = await CreateRunner(dir).RunAsync(graph);

        _output.WriteLine($"[clash] overwrite={overwrite} {Counts(second)} files={string.Join(',', dir.OutputFiles.Order(StringComparer.Ordinal))}");
        second.AlreadyThere.Should().Be(3, Errors(second));
        dir.OutputFiles.Should().BeEquivalentTo("x.txt", "x_1.txt", "x_2.txt");
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.OutputPath), _output, "output");
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task Same_name_size_and_date_do_not_make_two_files_the_same(string mode)
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        var stamp = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        string original = Path.Combine(input, "f.txt");
        string existing = Path.Combine(dir.OutputPath, "f.txt");
        await File.WriteAllTextAsync(original, "ONE");
        await File.WriteAllTextAsync(existing, "TWO");
        File.SetLastWriteTimeUtc(original, stamp);
        File.SetLastWriteTimeUtc(existing, stamp);
        var before = TreeSnapshot.Take(dir.OutputPath);

        ExecutionResult result = await CreateRunner(dir).RunAsync(Graph(input, new { path = dir.OutputPath, mode }));

        _output.WriteLine($"[lookalike] {mode}: {Counts(result)} original-kept={File.Exists(original)}");
        result.Failed.Should().Be(1);
        result.AlreadyThere.Should().Be(0);
        (await File.ReadAllTextAsync(original)).Should().Be("ONE");
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.OutputPath), _output, "output");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Moved_original_stays_when_a_copy_of_it_was_already_there(bool moveFirst)
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string moved = CreateFolder(dir, "moved");
        string[] names = ["a.txt", "b.txt", "c.txt"];
        await WriteAsync(input, names);

        // b.txt was never copied before, so only b.txt may go.
        foreach (string name in new[] { "a.txt", "c.txt" })
        {
            File.Copy(Path.Combine(input, name), Path.Combine(dir.OutputPath, name));
        }

        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition move = PipelineBuilder.Node("FolderOutput", new { path = moved, mode = "move" });
        NodeDefinition copy = PipelineBuilder.Node("FolderOutput", new { path = dir.OutputPath, mode = "copy" });
        var graph = new PipelineGraph { Nodes = { source, move, copy } };
        foreach (NodeDefinition target in moveFirst ? new[] { move, copy } : [copy, move])
        {
            graph.Connections.Add(new Connection { FromNode = source.Id, ToNode = target.Id });
        }

        ExecutionResult result = await CreateRunner(dir).RunAsync(graph);

        string[] kept = [.. Directory.GetFiles(input).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
        string[] said = [.. result.Jobs.SelectMany(j => j.NodeLog).Where(l => l.StartsWith("Move: kept original", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
        _output.WriteLine($"[sibling] move-first={moveFirst} {Counts(result)} kept={string.Join(',', kept)} log='{string.Join(" | ", said)}'");
        result.Succeeded.Should().Be(4, Errors(result));
        result.AlreadyThere.Should().Be(2);
        kept.Should().Equal("a.txt", "c.txt");
        said.Should().HaveCount(2);
        Directory.GetFiles(moved).Should().HaveCount(3);
    }

    [Fact]
    public async Task Move_after_a_run_that_stopped_before_deleting_keeps_the_originals()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        await WriteAsync(input, "a.txt", "b.txt", "c.txt");
        await CreateRunner(dir).RunAsync(Graph(input, new { path = dir.OutputPath, mode = "copy" }));
        var inputBefore = TreeSnapshot.Take(input);
        var outputBefore = TreeSnapshot.Take(dir.OutputPath);

        ExecutionResult result = await CreateRunner(dir).RunAsync(Graph(input, new { path = dir.OutputPath, mode = "move" }));

        int said = result.Jobs.Count(j => j.NodeLog.Any(l => l.StartsWith("Move: kept original", StringComparison.Ordinal)));
        _output.WriteLine($"[after-crash] {Counts(result)} originals-kept={Directory.GetFiles(input).Length} said={said}");
        result.AlreadyThere.Should().Be(3, Errors(result));
        said.Should().Be(3);
        TreeSnapshot.AssertUnchanged(inputBefore, TreeSnapshot.Take(input), _output, "input");
        TreeSnapshot.AssertUnchanged(outputBefore, TreeSnapshot.Take(dir.OutputPath), _output, "output");
    }

    [Fact]
    public async Task Unchanged_rerun_with_backups_on_makes_none()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        await WriteAsync(input, "a.txt", "b.txt", "c.txt");
        PipelineGraph graph = Graph(input, new { path = dir.OutputPath, overwrite = true, enableBackup = true });
        await CreateRunner(dir).RunAsync(graph);
        var before = TreeSnapshot.Take(dir.OutputPath);

        ExecutionResult second = await CreateRunner(dir).RunAsync(graph);

        _output.WriteLine($"[no-backup] {Counts(second)} files={string.Join(',', dir.OutputFiles.Order(StringComparer.Ordinal))}");
        second.AlreadyThere.Should().Be(3, Errors(second));
        dir.OutputFiles.Should().HaveCount(3);
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.OutputPath), _output, "output");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dry_run_opens_nothing_and_is_right_wherever_it_is_sure(bool overwrite)
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string[] names = ["clash.txt", "longer.txt", "new.txt", "other.txt", "same.txt"];
        await WriteAsync(input, names);
        await WriteAsync(CreateFolder(dir, Path.Combine("in", "s1")), "clash.txt", "same.txt");
        await WriteAsync(CreateFolder(dir, Path.Combine("in", "s2")), "longer.txt", "last.txt");
        string output = dir.OutputPath;
        File.Copy(Path.Combine(input, "same.txt"), Path.Combine(output, "same.txt"));
        await File.WriteAllTextAsync(Path.Combine(output, "other.txt"), new string('x', (int)new FileInfo(Path.Combine(input, "other.txt")).Length));
        await File.WriteAllTextAsync(Path.Combine(output, "longer.txt"), new string('x', 500));
        File.Copy(Path.Combine(input, "s1", "clash.txt"), Path.Combine(output, "clash_1.txt"));
        PipelineGraph graph = Graph(input, new { path = output, overwrite }, recursive: true);

        ExecutionResult dry;
        using (ContentOpenTrap.Arm([.. Directory.GetFiles(input, "*", SearchOption.AllDirectories), .. Directory.GetFiles(output)]))
        {
            dry = await CreateRunner(dir).RunAsync(graph, dryRun: true);
        }

        ExecutionResult live = await CreateRunner(dir).RunAsync(graph);

        var liveByOriginal = live.Jobs.ToDictionary(j => j.OriginalPath, StringComparer.Ordinal);
        foreach (FileJob job in dry.Jobs.OrderBy(j => j.OriginalPath, StringComparer.Ordinal))
        {
            FileJob real = liveByOriginal[job.OriginalPath];
            _output.WriteLine($"[dry] overwrite={overwrite} {Path.GetRelativePath(input, job.OriginalPath)}: dry={job.Status} {job.FileName} {job.PreviewMarker?.ToString() ?? "sure"} live={real.Status} {real.FileName}{(real.AlreadyThere ? " already there" : string.Empty)}");
        }

        FileJob[] sure = [.. dry.Jobs.Where(j => j.PreviewMarker is null)];
        FileJob[] compared = [.. dry.Jobs.Where(j => j.PreviewMarker == PreviewMarker.CheckedAtRun)];
        FileJob[] unresolved = [.. dry.Jobs.Where(j => j.PreviewMarker == PreviewMarker.Unresolved)];
        _output.WriteLine($"[dry] overwrite={overwrite} sure={sure.Length} compared-at-run={compared.Length} unresolved={unresolved.Length}");
        sure.Should().NotBeEmpty().And.OnlyContain(j => j.Status == liveByOriginal[j.OriginalPath].Status && j.CurrentPath == liveByOriginal[j.OriginalPath].CurrentPath);
        compared.Select(j => Path.GetRelativePath(input, j.OriginalPath)).Should().BeEquivalentTo("other.txt", Path.Combine("s1", "same.txt"));
        compared.Should().OnlyContain(j => j.NodeLog.Last().Contains("already exists; compared when the run starts", StringComparison.Ordinal));

        // The files in s1 come first. s1/clash.txt may already be there as clash_1.txt. s1/same.txt takes the name same.txt
        // for certain only with overwrite on; with it off it may fail there, which leaves the name to the other same.txt.
        string[] expected = overwrite ? [Path.Combine("s1", "clash.txt")] : [Path.Combine("s1", "clash.txt"), "same.txt"];
        unresolved.Select(j => Path.GetRelativePath(input, j.OriginalPath)).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task Cancelled_comparison_ends_the_run_and_leaves_no_trace()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        byte[] content = new byte[200_000];
        new Random(1).NextBytes(content);
        foreach (string folder in new[] { input, dir.OutputPath })
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "f.bin"), content);
        }

        await File.WriteAllTextAsync(Path.Combine(dir.OutputPath, "f.bin.bak"), "an earlier backup");
        PipelineGraph graph = Graph(input, new { path = dir.OutputPath, mode = "move", overwrite = true, enableBackup = true });
        var before = TreeSnapshot.Take(dir.Path);
        using var cancellation = new CancellationTokenSource();
        int reads = 0;
        PipelineRunner runner = CreateRunner(dir, path => new ReadHook(FileComparison.OpenForReading(path), () =>
        {
            reads++;
            cancellation.Cancel();
        }));

        Exception? thrown = await Record.ExceptionAsync(() => runner.RunAsync(graph, ct: cancellation.Token));

        _output.WriteLine($"[cancelled] ended-with={thrown?.GetType().Name ?? "nothing"} reads={reads}");
        thrown.Should().BeAssignableTo<OperationCanceledException>();
        reads.Should().Be(1);
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "everything");
        ExecutionResult again = await CreateRunner(dir).RunAsync(graph);
        _output.WriteLine($"[cancelled] again: {Counts(again)}");
        again.AlreadyThere.Should().Be(1, Errors(again));
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "everything after the second try");
    }

    [Fact]
    public async Task File_that_cannot_be_compared_fails_and_is_never_replaced()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        await File.WriteAllTextAsync(Path.Combine(input, "f.txt"), "ONE");
        string existing = Path.Combine(dir.OutputPath, "f.txt");
        await File.WriteAllTextAsync(existing, "TWO");
        PipelineRunner runner = CreateRunner(dir, path => string.Equals(path, existing, StringComparison.Ordinal)
            ? throw new UnauthorizedAccessException("simulated read error")
            : FileComparison.OpenForReading(path));

        ExecutionResult result = await runner.RunAsync(Graph(input, new { path = dir.OutputPath, mode = "move", overwrite = true }));

        _output.WriteLine($"[unreadable] {Counts(result)} error='{Errors(result)}'");
        result.Failed.Should().Be(1);
        Errors(result).Should().Contain("simulated read error");
        (await File.ReadAllTextAsync(existing)).Should().Be("TWO");
        (await File.ReadAllTextAsync(Path.Combine(input, "f.txt"))).Should().Be("ONE");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_onto_itself_is_already_there(bool overwrite)
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        await WriteAsync(input, "a.txt", "b.txt");
        var before = TreeSnapshot.Take(input);
        PipelineGraph graph = Graph(input, new { path = input, overwrite });

        ExecutionResult dry = await CreateRunner(dir).RunAsync(graph, dryRun: true);
        ExecutionResult live = await CreateRunner(dir).RunAsync(graph);

        _output.WriteLine($"[in-place] overwrite={overwrite} dry: {Counts(dry)} live: {Counts(live)}");
        dry.AlreadyThere.Should().Be(2, "one file is itself without reading it");
        live.AlreadyThere.Should().Be(2, Errors(live));
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(input), _output, "input");
    }

    [Fact]
    public async Task Resize_onto_itself_is_done()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string photo = Path.Combine(input, "photo.jpg");
        TestFileFactory.CreatePhoto(photo, 400, 200, seed: 1);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("ImageResize", new { width = 100 })
            .AddOutput("FolderOutput", new { path = input, overwrite = true })
            .Build();

        ExecutionResult result = await CreateRunner(dir).RunAsync(graph);

        ImageInfo info = await Image.IdentifyAsync(photo);
        _output.WriteLine($"[in-place] resize: {Counts(result)} size={info.Width}x{info.Height}");
        result.Succeeded.Should().Be(1, Errors(result));
        info.Width.Should().Be(100);
    }

    [Fact]
    public async Task Two_runs_that_deliver_one_new_name_at_once_never_replace_each_other()
    {
        const int rounds = 300;
        using var dir = new TempDirectory();
        string[] sources = [Path.Combine(dir.Path, "one.txt"), Path.Combine(dir.Path, "two.txt")];
        await File.WriteAllTextAsync(sources[0], "ONE");
        await File.WriteAllTextAsync(sources[1], "TWO");
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["path"] = JsonSerializer.SerializeToElement(dir.OutputPath) });
        int bothDelivered = 0;
        int noneDelivered = 0;
        for (int round = 0; round < rounds; round++)
        {
            using var together = new Barrier(sources.Length);
            var deliveries = new List<Task<bool>>();
            foreach (string source in sources)
            {
                using RunContext context = TestRunContext.Live();
                var job = new FileJob { OriginalPath = source, ContentPath = source, CurrentPath = $"r{round}.txt" };
                DestinationClaim? claim = await node.ClaimDestinationAsync(job, context);
                deliveries.Add(Task.Factory.StartNew(
                    async () =>
                    {
                        together.SignalAndWait();
                        return await Record.ExceptionAsync(() => node.ConsumeAsync(job, claim, context)) is null;
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default).Unwrap());
            }

            int delivered = (await Task.WhenAll(deliveries)).Count(ok => ok);
            bothDelivered += delivered == 2 ? 1 : 0;
            noneDelivered += delivered == 0 ? 1 : 0;
        }

        _output.WriteLine($"[same-moment] rounds={rounds} both-said-delivered={bothDelivered} neither={noneDelivered}");
        bothDelivered.Should().Be(0, "the second delivery replaced the first");
        noneDelivered.Should().Be(0);
        Directory.GetFiles(dir.OutputPath).Should().HaveCount(rounds, "no temporary file is left");
    }

    private static (string Input, string Output) CreatePictures(TempDirectory dir)
    {
        string root = CreateFolder(dir, "root");
        string input = Path.Combine(root, "input");
        for (int i = 1; i <= 3; i++)
        {
            TestFileFactory.CreatePhoto(Path.Combine(input, $"photo{i}.jpg"), 640, 480, seed: i);
        }

        TestFileFactory.CreateTestPng(Path.Combine(input, "drawing.png"), 300, 200);
        return (input, Directory.CreateDirectory(Path.Combine(root, "output")).FullName);
    }

    private static PipelineGraph Graph(string input, object outputConfig, bool recursive = false) =>
        PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, recursive })
            .AddOutput("FolderOutput", outputConfig)
            .Build();

    private static PipelineRunner CreateRunner(TempDirectory dir, Func<string, Stream>? openForComparing = null) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
        {
            OpenForComparing = openForComparing ?? FileComparison.OpenForReading,
        };

    private static string CreateFolder(TempDirectory dir, string name) => Directory.CreateDirectory(Path.Combine(dir.Path, name)).FullName;

    private static async Task WriteAsync(string folder, params string[] names)
    {
        foreach (string name in names)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name), $"{Path.GetFileName(folder)}/{name}");
        }
    }

    private static Dictionary<string, byte[]> Read(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f), File.ReadAllBytes, StringComparer.Ordinal);

    private static string Counts(ExecutionResult result) =>
        $"succeeded={result.Succeeded} failed={result.Failed} skipped={result.Skipped} already-there={result.AlreadyThere}";

    private static string Errors(ExecutionResult result) =>
        string.Join(" | ", result.Jobs.Where(j => j.ErrorMessage is not null).Select(j => j.ErrorMessage));

    [GeneratedRegex(@"\{(counter|date)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NameFromTheRun();

    /// <summary>Calls back after every read that returned.</summary>
    private sealed class ReadHook(Stream inner, Action afterRead) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken);
            afterRead();
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
