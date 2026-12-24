using System.Collections.Concurrent;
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

public class MoveOutputTests
{
    private readonly ITestOutputHelper _output;

    public MoveOutputTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task In_place_move_keeps_the_delivered_file()
    {
        using var dir = new TempDirectory();
        string data = Path.Combine(dir.Path, "data");
        Directory.CreateDirectory(data);
        string file = Path.Combine(data, "f.txt");
        await File.WriteAllTextAsync(file, "IN PLACE");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = data })
            .AddTransform("RenamePattern", new { pattern = "{name}{ext}" })
            .AddOutput("FolderOutput", new { path = data, mode = "move", overwrite = true })
            .Build();

        ExecutionResult result = await new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph);

        string listing = $"succeeded={result.Succeeded} failed={result.Failed} data: "
            + string.Join(", ", Directory.GetFiles(data).Select(f => Path.GetFileName(f)));
        _output.WriteLine($"[move] {listing}");
        result.AlreadyThere.Should().Be(1, listing);
        File.Exists(file).Should().BeTrue(listing);
        (await File.ReadAllTextAsync(file)).Should().Be("IN PLACE", listing);
    }

    [Fact]
    public async Task Copy_and_move_outputs_both_deliver_before_the_original_is_deleted()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        string original = Path.Combine(input, "f.txt");
        await File.WriteAllTextAsync(original, "ORIGINAL");
        string copyOutput = Path.Combine(dir.Path, "outA");
        string moveOutput = Path.Combine(dir.Path, "outB");
        Directory.CreateDirectory(moveOutput);
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition copy = PipelineBuilder.Node("FolderOutput", new { path = copyOutput, mode = "copy" });
        NodeDefinition move = PipelineBuilder.Node("FolderOutput", new { path = moveOutput, mode = "move" });
        var graph = new PipelineGraph
        {
            Nodes = { source, copy, move },
            Connections = { Wire(source, copy), Wire(source, move) },
        };

        ExecutionResult result = await CreateRunner(dir).RunAsync(graph);

        string listing = Listing(result, input, copyOutput, moveOutput);
        _output.WriteLine($"[copy+move] {listing}");
        result.Succeeded.Should().Be(2, listing);
        (await File.ReadAllTextAsync(Path.Combine(copyOutput, "f.txt"))).Should().Be("ORIGINAL", listing);
        (await File.ReadAllTextAsync(Path.Combine(moveOutput, "f.txt"))).Should().Be("ORIGINAL", listing);
        File.Exists(original).Should().BeFalse(listing);
    }

    /// <summary>
    /// The original goes for every output at once, so a copy that is still only in memory would be lost in a power cut
    /// too. Without a move nothing goes, and no delivery waits for the disk.
    /// </summary>
    [Theory]
    [InlineData("move", true)]
    [InlineData("copy", false)]
    public async Task Every_delivery_is_on_disk_before_an_original_goes(string mode, bool waits)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        string original = Path.Combine(input, "f.txt");
        await File.WriteAllTextAsync(original, "ORIGINAL");
        string copyOutput = Path.Combine(dir.Path, "outA");
        string otherOutput = Path.Combine(dir.Path, "outB");
        Directory.CreateDirectory(otherOutput);
        var flushed = new ConcurrentBag<(string? Folder, long Length, bool OriginalThere)>();
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(
            "FolderOutput",
            () => new FolderOutputNode(NullLogger<FolderOutputNode>.Instance)
            {
                FlushToDisk = file => flushed.Add((Path.GetDirectoryName(file.Name), RandomAccess.GetLength(file.SafeFileHandle), File.Exists(original))),
            },
            "Folder Output",
            NodeCategory.Output,
            () => FolderOutputNode.ConfigSchema);
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition copy = PipelineBuilder.Node("FolderOutput", new { path = copyOutput, mode = "copy" });
        NodeDefinition other = PipelineBuilder.Node("FolderOutput", new { path = otherOutput, mode });
        var graph = new PipelineGraph
        {
            Nodes = { source, copy, other },
            Connections = { Wire(source, copy), Wire(source, other) },
        };

        ExecutionResult result = await new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph);

        _output.WriteLine($"[flush] mode={mode} flushed={string.Join(", ", flushed.Select(f => $"{Path.GetFileName(f.Folder)} length={f.Length} original-there={f.OriginalThere}"))}");
        result.Succeeded.Should().Be(2, Listing(result, input, copyOutput, otherOutput));
        File.Exists(original).Should().Be(!waits);
        flushed.Should().BeEquivalentTo(waits ? [(copyOutput, 8L, true), (otherOutput, 8L, true)] : Array.Empty<(string?, long, bool)>());
    }

    /// <summary>
    /// First the entry of a folder the run makes, then the bytes, then the name of the copy: only after that may the
    /// original go. Nothing waits in a pipeline that only copies.
    /// </summary>
    [Theory]
    [InlineData("move")]
    [InlineData("copy")]
    public async Task Original_goes_once_the_name_of_its_copy_is_on_disk(string mode)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        string original = Path.Combine(Directory.CreateDirectory(Path.Combine(input, "trip", "day")).FullName, "f.txt");
        await File.WriteAllTextAsync(original, "f");
        string output = Directory.CreateDirectory(Path.Combine(dir.Path, "out")).FullName;
        string delivered = Path.Combine(output, "trip", "day", "f.txt");
        var events = new List<string>();
        void Note(string what) => events.Add($"{what}: copy {(File.Exists(delivered) ? "there" : "not there")}, original {(File.Exists(original) ? "there" : "gone")}");
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(
            "FolderOutput",
            () => new FolderOutputNode(NullLogger<FolderOutputNode>.Instance) { FlushToDisk = _ => Note("bytes") },
            "Folder Output",
            NodeCategory.Output,
            () => FolderOutputNode.ConfigSchema);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, recursive = true })
            .AddOutput("FolderOutput", new { path = output, mode, preserveStructure = true, sourceBasePath = input })
            .Build();
        var runner = new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot) { SyncFolder = folder => Note(Path.GetFileName(folder)) };

        ExecutionResult result = await runner.RunAsync(graph);

        result.Succeeded.Should().Be(1);
        bool moves = string.Equals(mode, "move", StringComparison.Ordinal);
        File.Exists(original).Should().Be(!moves);
        events.Should().Equal(moves
            ?
            [
                "trip: copy not there, original there",
                "out: copy not there, original there",
                "bytes: copy not there, original there",
                "day: copy there, original there",
            ]
            : Array.Empty<string>());
    }

    [Fact]
    public async Task Failing_branch_keeps_the_original()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        string original = Path.Combine(input, "f.jpg");
        await File.WriteAllTextAsync(original, "NOT AN IMAGE");
        string moveOutput = Path.Combine(dir.Path, "outA");
        Directory.CreateDirectory(moveOutput);
        string convertOutput = Path.Combine(dir.Path, "outB");
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition move = PipelineBuilder.Node("FolderOutput", new { path = moveOutput, mode = "move" });
        NodeDefinition convert = PipelineBuilder.Node("ImageConvert", new { format = "png" });
        NodeDefinition converted = PipelineBuilder.Node("FolderOutput", new { path = convertOutput, mode = "copy" });
        var graph = new PipelineGraph
        {
            Nodes = { source, move, convert, converted },
            Connections = { Wire(source, move), Wire(source, convert), Wire(convert, converted) },
        };

        ExecutionResult result = await CreateRunner(dir).RunAsync(graph);

        string listing = Listing(result, input, moveOutput, convertOutput);
        _output.WriteLine($"[failing-branch] {listing}");
        result.Succeeded.Should().Be(1, listing);
        result.Failed.Should().Be(1, listing);
        (await File.ReadAllTextAsync(Path.Combine(moveOutput, "f.jpg"))).Should().Be("NOT AN IMAGE", listing);
        File.Exists(original).Should().BeTrue(listing);
        (await File.ReadAllTextAsync(original)).Should().Be("NOT AN IMAGE", listing);
    }

    [Fact]
    public async Task Extra_job_is_delivered_before_the_moved_original_is_deleted()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        string original = Path.Combine(input, "f.txt");
        await File.WriteAllTextAsync(original, "ORIGINAL");
        string moveOutput = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(moveOutput);
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(ExtraCopyTransform.RegisteredTypeKey, () => new ExtraCopyTransform(), "Extra Copy", NodeCategory.Transform, () => []);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform(ExtraCopyTransform.RegisteredTypeKey, new { })
            .AddOutput("FolderOutput", new { path = moveOutput, mode = "move" })
            .Build();

        // One delivery at a time, so a deletion after the first delivery would come before the second.
        ExecutionResult result = await new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, maxConcurrency: 1, stagingRoot: dir.StagingRoot)
            .RunAsync(graph);

        string listing = Listing(result, input, moveOutput);
        _output.WriteLine($"[extra-job] {listing}");
        result.Succeeded.Should().Be(2, listing);
        (await File.ReadAllTextAsync(Path.Combine(moveOutput, "f.txt"))).Should().Be("ORIGINAL", listing);
        (await File.ReadAllTextAsync(Path.Combine(moveOutput, "copy-f.txt"))).Should().Be("ORIGINAL", listing);
        File.Exists(original).Should().BeFalse(listing);
    }

    [Fact]
    public async Task In_place_move_never_deletes_another_files_delivery()
    {
        using var dir = new TempDirectory();
        string data = await CreateRenumberCaseAsync(dir);

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 2)
            .RunAsync(RenumberInPlace(data, new { path = data, mode = "move", overwrite = true }));

        string listing = await ContentsAsync(result, data);
        _output.WriteLine($"[renumber-move] {listing}");
        result.Succeeded.Should().Be(2, listing);
        result.Failed.Should().Be(0, listing);
        Directory.GetFiles(data).Select(f => Path.GetFileName(f)).Should().BeEquivalentTo(["001.txt", "002.txt"], listing);
        (await File.ReadAllTextAsync(Path.Combine(data, "001.txt"))).Should().Be("TWO", listing);
        (await File.ReadAllTextAsync(Path.Combine(data, "002.txt"))).Should().Be("AAA", listing);
    }

    [Fact]
    public async Task In_place_renumber_needs_no_staging_folder()
    {
        using var dir = new TempDirectory();
        string data = await CreateRenumberCaseAsync(dir);
        string blocker = Path.Combine(dir.Path, "blocker");
        await File.WriteAllTextAsync(blocker, "a file where the staging folder would go");
        var runner = new PipelineRunner(
            NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, maxConcurrency: 2, Path.Combine(blocker, "staging"));

        ExecutionResult result = await runner.RunAsync(RenumberInPlace(data, new { path = data, mode = "move", overwrite = true }));

        string listing = await ContentsAsync(result, data);
        _output.WriteLine($"[renumber-unstaged] {listing}");
        result.Succeeded.Should().Be(2, listing);
        (await File.ReadAllTextAsync(Path.Combine(data, "001.txt"))).Should().Be("TWO", listing);
        (await File.ReadAllTextAsync(Path.Combine(data, "002.txt"))).Should().Be("AAA", listing);
        File.Exists(Path.Combine(data, "a.txt")).Should().BeFalse(listing);
    }

    [Theory]
    [InlineData("asc", false)]
    [InlineData("desc", true)]
    public async Task Dry_run_says_which_files_trade_names(string direction, bool trade)
    {
        using var dir = new TempDirectory();
        string data = Directory.CreateDirectory(Path.Combine(dir.Path, "data")).FullName;
        string one = Path.Combine(data, "001.txt");
        string two = Path.Combine(data, "002.txt");
        await File.WriteAllTextAsync(one, "ONE");

        // Another size, so the dry run knows without reading that each replaces the other.
        await File.WriteAllTextAsync(two, "TWO, LONGER");
        var before = TreeSnapshot.Take(data);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = data })
            .AddTransform("Sort", new { field = "filename", direction })
            .AddTransform("RenamePattern", new { pattern = "{counter:000}{ext}", startIndex = 1 })
            .AddOutput("FolderOutput", new { path = data, mode = "move", overwrite = true })
            .Build();

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 2).RunAsync(graph, dryRun: true);

        string listing = string.Join(" | ", result.Jobs.Select(j => $"{Path.GetFileName(j.OriginalPath)}→{j.FileName} {j.Status}: {string.Join("; ", j.NodeLog)}"));
        _output.WriteLine($"[renumber-dry] {listing}");
        string[] lines = [.. result.Jobs.OrderBy(j => j.OriginalPath, StringComparer.Ordinal).SelectMany(j => j.NodeLog).Where(line => line.Contains("second name", StringComparison.Ordinal))];
        lines.Should().Equal(
            trade ? new[] { one, two }.Select(path => $"Would keep '{path}' under a second name first: files of this run trade names [dry-run]") : [],
            listing);
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(data), _output, "renumber dry run");
        Directory.Exists(dir.StagingRoot).Should().BeFalse(listing);
    }

    [Fact]
    public async Task In_place_move_with_backup_never_deletes_another_files_delivery()
    {
        using var dir = new TempDirectory();
        string data = await CreateRenumberCaseAsync(dir);

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 2)
            .RunAsync(RenumberInPlace(data, new { path = data, mode = "move", overwrite = true, enableBackup = true }));

        string listing = await ContentsAsync(result, data);
        _output.WriteLine($"[renumber-backup] {listing}");
        result.Succeeded.Should().Be(2, listing);
        result.Failed.Should().Be(0, listing);
        Directory.GetFiles(data).Select(f => Path.GetFileName(f)).Should().BeEquivalentTo(["001.txt", "002.txt", "002.txt.bak"], listing);
        (await File.ReadAllTextAsync(Path.Combine(data, "001.txt"))).Should().Be("TWO", listing);
        (await File.ReadAllTextAsync(Path.Combine(data, "002.txt"))).Should().Be("AAA", listing);
        (await File.ReadAllTextAsync(Path.Combine(data, "002.txt.bak"))).Should().Be("TWO", listing);
    }

    /// <summary>What lies in the output folder is a result, not an original: only Overwrite Existing replaces it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Second_run_into_a_subfolder_of_a_recursive_source_reads_no_result_again(bool overwrite)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        string output = Path.Combine(input, "out");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "NEW");
        await File.WriteAllTextAsync(Path.Combine(output, "a.txt"), "OLD");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, recursive = true })
            .AddOutput("FolderOutput", new { path = output, mode = "move", overwrite })
            .Build();

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 1).RunAsync(graph);

        string listing = await ContentsAsync(result, input, output);
        _output.WriteLine($"[recursive-move] {listing}");
        result.Should().BeEquivalentTo(new { TotalFiles = 1, Succeeded = overwrite ? 1 : 0, Failed = overwrite ? 0 : 1 }, listing);
        File.Exists(Path.Combine(input, "a.txt")).Should().Be(!overwrite, listing);
        string[] delivered = await Task.WhenAll(Directory.GetFiles(output).Select(f => File.ReadAllTextAsync(f)));
        delivered.Should().BeEquivalentTo([overwrite ? "NEW" : "OLD"], listing);
    }

    [Fact]
    public async Task Claimed_original_behind_a_link_retargeted_during_the_run_is_kept()
    {
        using var dir = new TempDirectory();
        string first = Path.Combine(dir.Path, "first");
        string second = Path.Combine(dir.Path, "second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        await File.WriteAllTextAsync(Path.Combine(first, "001.txt"), "ONE");
        await File.WriteAllTextAsync(Path.Combine(first, "a.txt"), "AAA");
        string unrelated = Path.Combine(second, "001.txt");
        await File.WriteAllTextAsync(unrelated, "OTHER");
        string input = Path.Combine(dir.Path, "in");
        RetargetAfterFirstDelivery retarget = await RetargetAfterFirstDelivery.CreateAsync(dir, input, first, second);

        // 001.txt is delivered first, because a.txt takes its place. The link then moves, so a.txt is not found any more.
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, filter = "*.txt" })
            .AddTransform("Sort", new { field = "filename", direction = "desc" })
            .AddTransform("RenamePattern", new { pattern = "{counter:000}{ext}", startIndex = 1 })
            .AddOutput("FolderOutput", new { path = first, mode = "move", overwrite = true })
            .Build();
        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 1).RunAsync(graph, progress: retarget);

        string listing = await ContentsAsync(result, first, second);
        _output.WriteLine($"[retargeted-claimed] {listing}");
        retarget.Retargeted.Should().BeTrue(listing);
        result.Succeeded.Should().Be(1, listing);
        (await File.ReadAllTextAsync(unrelated)).Should().Be("OTHER", listing);
        (await File.ReadAllTextAsync(Path.Combine(first, "a.txt"))).Should().Be("AAA", listing);
        (await File.ReadAllTextAsync(Path.Combine(first, "001.txt"))).Should().Be("ONE", listing);
        (await File.ReadAllTextAsync(Path.Combine(first, "002.txt"))).Should().Be("ONE", listing);
    }

    [Fact]
    public async Task Moved_original_behind_a_link_retargeted_during_the_run_is_kept()
    {
        using var dir = new TempDirectory();
        string first = Path.Combine(dir.Path, "first");
        string second = Path.Combine(dir.Path, "second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        await File.WriteAllTextAsync(Path.Combine(first, "a.txt"), "AAA");
        await File.WriteAllTextAsync(Path.Combine(first, "b.txt"), "BBB");
        string unrelated = Path.Combine(second, "b.txt");
        await File.WriteAllTextAsync(unrelated, "OTHER");
        string input = Path.Combine(dir.Path, "in");
        string output = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(output);
        RetargetAfterFirstDelivery retarget = await RetargetAfterFirstDelivery.CreateAsync(dir, input, first, second);

        // The link moves after a.txt is delivered and before b.txt's job ends; nothing claims b.txt.
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, filter = "*.txt" })
            .AddTransform("Sort", new { field = "filename", direction = "asc" })
            .AddOutput("FolderOutput", new { path = output, mode = "move" })
            .Build();
        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 1).RunAsync(graph, progress: retarget);

        string listing = await ContentsAsync(result, first, second, output);
        _output.WriteLine($"[retargeted-unclaimed] {listing}");
        retarget.Retargeted.Should().BeTrue(listing);
        result.Succeeded.Should().Be(2, listing);
        File.Exists(Path.Combine(first, "a.txt")).Should().BeFalse(listing);
        (await File.ReadAllTextAsync(Path.Combine(first, "b.txt"))).Should().Be("BBB", listing);
        (await File.ReadAllTextAsync(unrelated)).Should().Be("OTHER", listing);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Original_changed_during_the_run_is_kept(bool grows)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        string original = Path.Combine(input, "f.txt");
        await File.WriteAllTextAsync(original, "FIRST");
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(OriginalChangingTransform.RegisteredTypeKey, () => new OriginalChangingTransform(grows), "Changing", NodeCategory.Transform, () => []);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform(OriginalChangingTransform.RegisteredTypeKey, new { })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "move" })
            .Build();

        ExecutionResult result = await new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph);

        string listing = Listing(result, input, dir.OutputPath);
        _output.WriteLine($"[changed-original] {listing}");
        result.Succeeded.Should().Be(1, listing);
        File.Exists(original).Should().BeTrue(listing);
        result.Jobs.Should().ContainSingle().Which.NodeLog.Should().Contain("Move: kept original 'f.txt': it changed during the run", listing);
    }

    [Fact]
    public async Task Original_another_program_still_has_open_for_writing_is_kept()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        string original = Path.Combine(input, "f.txt");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "move" })
            .Build();

        // The writer pauses for the whole run, so size and write time never change. FileShare.ReadWrite takes no lock on Linux.
        var writer = new FileStream(original, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
        await using (writer)
        {
            await writer.WriteAsync("FIRST"u8.ToArray());
            await writer.FlushAsync();

            ExecutionResult result = await CreateRunner(dir).RunAsync(graph);

            string listing = Listing(result, input, dir.OutputPath);
            _output.WriteLine($"[open-writer] {listing}");
            File.Exists(original).Should().BeTrue(listing);
            await writer.WriteAsync(" SECOND"u8.ToArray());
        }

        (await File.ReadAllTextAsync(original)).Should().Be("FIRST SECOND");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_to_a_missing_output_folder_is_refused(bool dryRun)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        string original = Path.Combine(input, "f.txt");
        await File.WriteAllTextAsync(original, "ORIGINAL");
        string missing = Path.Combine(dir.Path, "unplugged", "out");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = missing, mode = "move" })
            .Build();

        ExecutionResult result = await CreateRunner(dir).RunAsync(graph, dryRun);

        string listing = Listing(result, input);
        _output.WriteLine($"[missing-output dryRun={dryRun}] {listing}");
        result.Failed.Should().Be(1, listing);
        result.Jobs.Should().ContainSingle().Which.ErrorMessage.Should().Contain($"output folder '{missing}' does not exist", listing);
        (await File.ReadAllTextAsync(original)).Should().Be("ORIGINAL", listing);
        Directory.Exists(Path.Combine(dir.Path, "unplugged")).Should().BeFalse(listing);
    }

    /// <summary>A folder renumbered in place: <c>002.txt</c> becomes <c>001.txt</c> and <c>a.txt</c> becomes <c>002.txt</c>.</summary>
    private static async Task<string> CreateRenumberCaseAsync(TempDirectory dir)
    {
        string data = Path.Combine(dir.Path, "data");
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "002.txt"), "TWO");
        await File.WriteAllTextAsync(Path.Combine(data, "a.txt"), "AAA");
        return data;
    }

    private static PipelineGraph RenumberInPlace(string data, object outputConfig) =>
        PipelineBuilder.New()
            .AddSource("FolderInput", new { path = data, filter = "*.txt" })
            .AddTransform("Sort", new { field = "filename", direction = "asc" })
            .AddTransform("RenamePattern", new { pattern = "{counter:000}{ext}", startIndex = 1 })
            .AddOutput("FolderOutput", outputConfig)
            .Build();

    private static async Task<string> ContentsAsync(ExecutionResult result, params string[] folders)
    {
        var parts = new List<string> { $"succeeded={result.Succeeded} failed={result.Failed} errors=[{string.Join("; ", result.Jobs.Select(j => j.ErrorMessage).OfType<string>())}]" };
        foreach (string folder in folders)
        {
            IEnumerable<string> files = Directory.Exists(folder) ? Directory.GetFiles(folder).Order(StringComparer.Ordinal) : [];
            foreach (string file in files)
            {
                parts.Add($"{Path.GetFileName(folder)}/{Path.GetFileName(file)}={await File.ReadAllTextAsync(file)}");
            }
        }

        return string.Join(" ", parts);
    }

    private static PipelineRunner CreateRunner(TempDirectory dir, int maxConcurrency = 0) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, maxConcurrency, dir.StagingRoot);

    private static Connection Wire(NodeDefinition from, NodeDefinition to) => new() { FromNode = from.Id, ToNode = to.Id };

    private static string Listing(ExecutionResult result, params string[] folders) =>
        $"succeeded={result.Succeeded} failed={result.Failed} errors=[{string.Join("; ", result.Jobs.Select(j => j.ErrorMessage).OfType<string>())}] "
        + string.Join(" ", folders.Select(folder => Path.GetFileName(folder) + ": "
            + (Directory.Exists(folder) ? string.Join(", ", Directory.GetFiles(folder).Select(f => Path.GetFileName(f))) : "-")));

    /// <summary>Returns each job together with one extra job that delivers the same content as copy-&lt;name&gt;.</summary>
    private sealed class ExtraCopyTransform : ITransformNode
    {
        public const string RegisteredTypeKey = "ExtraCopy";

        public string TypeKey => RegisteredTypeKey;

        public void Configure(IDictionary<string, JsonElement> config)
        {
        }

        public Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
        {
            FileJob extra = context.Branch(job);
            extra.CurrentPath = Path.Combine(job.DirectoryName, "copy-" + job.FileName);
            return Task.FromResult<IEnumerable<FileJob>>([job, extra]);
        }
    }

    /// <summary>
    /// A link to one folder that, once the first file of the run is processed, names another: the link is
    /// moved aside and a prepared link to the other folder takes its name. Reported synchronously by the run.
    /// </summary>
    private sealed class RetargetAfterFirstDelivery : IProgress<PipelineProgressEvent>
    {
        private readonly string _link;
        private readonly string _next;
        private readonly string _parked;

        private RetargetAfterFirstDelivery(string link, string next, string parked)
        {
            _link = link;
            _next = next;
            _parked = parked;
        }

        public bool Retargeted { get; private set; }

        public static async Task<RetargetAfterFirstDelivery> CreateAsync(TempDirectory dir, string link, string target, string nextTarget)
        {
            string next = Path.Combine(dir.Path, "next-link");
            await LinkFactory.CreateDirectoryLinkAsync(link, target);
            await LinkFactory.CreateDirectoryLinkAsync(next, nextTarget);
            return new RetargetAfterFirstDelivery(link, next, Path.Combine(dir.Path, "parked-link"));
        }

        public void Report(PipelineProgressEvent value)
        {
            if (value is FileProcessed && !Retargeted)
            {
                Retargeted = true;
                Directory.Move(_link, _parked);
                Directory.Move(_next, _link);
            }
        }
    }
}
