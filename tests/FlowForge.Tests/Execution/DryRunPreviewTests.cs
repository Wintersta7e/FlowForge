using System.Text.Json;
using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

public partial class DryRunPreviewTests
{
    private readonly ITestOutputHelper _output;

    public DryRunPreviewTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [MemberData(nameof(PreviewPipelineRows.PreviewRows), MemberType = typeof(PreviewPipelineRows))]
    public async Task Preview_destinations_equal_live_destinations(string row)
    {
        using var dir = new TempDirectory();
        string root = Path.Combine(dir.Path, "root");
        PreviewPipelineRows.CreateFixture(Path.Combine(root, "input"));
        await PrepopulateOutputAsync(row, dir, root);

        var before = TreeSnapshot.Take(root);
        PipelineGraph dryGraph = await LoadReplacingAsync(row, root);

        // Without its dates a row that names files by them has no names to compare.
        bool namesByDate = Mentions(dryGraph, "{taken");
        ExecutionResult dry = await CreateRunner(dir.StagingRoot).RunAsync(dryGraph, dryRun: true, readDates: namesByDate, progress: null, CancellationToken.None);
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(root), _output, row);
        ExecutionResult live = await CreateRunner(dir.StagingRoot).RunAsync(await LoadReplacingAsync(row, root));

        Dictionary<(string Original, int Branch), FileJob> liveByOriginal = ByOriginalAndBranch(live.Jobs, j => j.CurrentPath);
        Dictionary<(string Original, int Branch), FileJob> dryByOriginal = ByOriginalAndBranch(dry.Jobs, PreviewPath);
        var previewByOriginal = dryByOriginal
            .Where(p => PreviewPath(p.Value) is not null)
            .ToDictionary(p => p.Key, p => PreviewPath(p.Value)!);

        // A job the live run did not deliver claimed nothing, so later names in its folder may shift.
        var skippedFolders = new HashSet<string>(
            previewByOriginal
                .Where(p => !liveByOriginal.TryGetValue(p.Key, out FileJob? j) || !IsInPlace(j))
                .Select(p => Path.GetDirectoryName(p.Value)!),
            StringComparer.OrdinalIgnoreCase);

        var mismatches = new List<string>();
        int compared = 0;
        foreach (((string Original, int Branch) key, FileJob job) in dryByOriginal.Where(p => p.Value.PreviewMarker != PreviewMarker.Unresolved))
        {
            liveByOriginal.TryGetValue(key, out FileJob? liveJob);
            string? preview = PreviewPath(job);
            string? delivered = liveJob is not null && IsInPlace(liveJob) ? liveJob.CurrentPath : null;
            string? folder = Path.GetDirectoryName(preview ?? delivered);
            if (folder is null || skippedFolders.Contains(folder))
            {
                continue;
            }

            compared++;
            if (!string.Equals(preview, delivered, StringComparison.Ordinal))
            {
                mismatches.Add($"{Path.GetFileName(job.OriginalPath)}: preview '{preview}' live '{delivered}'");
            }
        }

        int unresolved = dry.Jobs.Count(j => j.PreviewMarker == PreviewMarker.Unresolved);
        int checkedAtRun = dry.Jobs.Count(j => j.PreviewMarker == PreviewMarker.CheckedAtRun);
        _output.WriteLine($"[preview] {row} compared={compared} unresolved={unresolved} checked_at_run={checkedAtRun}");
        mismatches.ForEach(_output.WriteLine);
        mismatches.Should().BeEmpty();

        // A dry run reads no tags, so a row naming files by metadata may compare nothing if it marks each job;
        // any other row must compare, or a regression marking every job unresolved would pass it unnoticed.
        (Mentions(dryGraph, "{meta:") ? compared + unresolved : compared).Should().BePositive("the row must preview at least one job");

        static bool Mentions(PipelineGraph graph, string part) =>
            graph.Nodes.Any(n => n.Config.Values.Any(v => v.GetRawText().Contains(part, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Claim_after_an_unresolved_claim_in_its_folder_is_unresolved()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        string[] files = ["a.txt", "b.txt", Path.Combine("sub", "c.txt")];
        foreach (string file in files)
        {
            string path = Path.Combine(input, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, file);
        }

        // Every file is renamed x.txt, so the suffixes show the claim order in each folder.
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, recursive = true })
            .AddTransform(UnresolvedPreviewNode.RegisteredTypeKey, new { })
            .AddTransform("RenamePattern", new { pattern = "x{ext}" })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, preserveStructure = true, sourceBasePath = input })
            .Build();
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(UnresolvedPreviewNode.RegisteredTypeKey, () => new UnresolvedPreviewNode("a.txt"), "Unresolved Preview", NodeCategory.Transform, () => []);

        ExecutionResult dry = await new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
            .RunAsync(graph, dryRun: true);

        var byFile = dry.Jobs.ToDictionary(j => Path.GetRelativePath(input, j.OriginalPath), StringComparer.Ordinal);
        foreach ((string file, FileJob job) in byFile)
        {
            string? preview = PreviewPath(job);
            _output.WriteLine($"[marker] {file} -> {(preview is null ? "none" : Path.GetRelativePath(dir.OutputPath, preview))} {job.PreviewMarker?.ToString() ?? "unmarked"}");
        }

        byFile.Keys.Should().BeEquivalentTo(files);
        Path.GetRelativePath(dir.OutputPath, PreviewPath(byFile["a.txt"])!).Should().Be("x.txt");
        Path.GetRelativePath(dir.OutputPath, PreviewPath(byFile["b.txt"])!).Should().Be("x_1.txt", "b.txt claims after a.txt in the same folder");
        byFile["b.txt"].PreviewMarker.Should().Be(PreviewMarker.Unresolved, "the name a.txt really gets is unknown, so b.txt's suffix is too");
        byFile[Path.Combine("sub", "c.txt")].PreviewMarker.Should().BeNull("no unresolved preview claimed in its folder");
    }

    [Fact]
    public async Task Claim_in_an_unresolved_folder_spelled_another_way_is_unresolved()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        string baseFolder = Path.Combine(input, "sub");
        Directory.CreateDirectory(baseFolder);
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(baseFolder, "b.txt"), "b");

        // a.txt sits outside the base folder and is delivered flat; b.txt sits in the base folder itself,
        // so its destination folder is the output folder followed by ".": one folder, two spellings.
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, recursive = true })
            .AddTransform(UnresolvedPreviewNode.RegisteredTypeKey, new { })
            .AddTransform("RenamePattern", new { pattern = "x{ext}" })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, preserveStructure = true, sourceBasePath = baseFolder })
            .Build();
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(UnresolvedPreviewNode.RegisteredTypeKey, () => new UnresolvedPreviewNode("a.txt"), "Unresolved Preview", NodeCategory.Transform, () => []);

        ExecutionResult dry = await new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
            .RunAsync(graph, dryRun: true);

        var byFile = dry.Jobs.ToDictionary(j => Path.GetRelativePath(input, j.OriginalPath), StringComparer.Ordinal);
        foreach ((string file, FileJob job) in byFile)
        {
            _output.WriteLine($"[marker] {file} -> {PreviewPath(job) ?? "none"} {job.PreviewMarker?.ToString() ?? "unmarked"}");
        }

        string b = Path.Combine("sub", "b.txt");
        byFile.Keys.Should().BeEquivalentTo(["a.txt", b]);
        Path.GetRelativePath(dir.OutputPath, PreviewPath(byFile[b])!).Should().Be("x_1.txt", "b.txt claims after a.txt in the same folder");
        byFile[b].PreviewMarker.Should().Be(PreviewMarker.Unresolved, "the name a.txt really gets is unknown, so b.txt's suffix is too");
    }

    [Fact]
    public async Task Size_filter_and_sort_match_live()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        foreach ((string name, int size) in new[] { ("a.bin", 3000), ("b.bin", 1500), ("c.bin", 200), ("d.bin", 5000), ("e.bin", 1000), ("f.bin", 1001) })
        {
            await File.WriteAllBytesAsync(Path.Combine(input, name), new byte[size]);
        }

        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("Filter", new { conditions = new[] { new { field = "size", @operator = "greaterthan", value = "1000" } } })
            .AddTransform("Sort", new { field = "size", direction = "asc" })
            .AddTransform("RenamePattern", new { pattern = "{counter:00}_{name}{ext}" })
            .AddOutput("FolderOutput", new { path = dir.OutputPath })
            .Build();

        ExecutionResult dry = await CreateRunner(dir.StagingRoot).RunAsync(graph, dryRun: true);
        ExecutionResult live = await CreateRunner(dir.StagingRoot).RunAsync(graph);

        string[] previewed = dry.Jobs.Select(PreviewPath).OfType<string>().Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        string[] delivered = live.Jobs.Where(j => j.Status == FileJobStatus.Succeeded)
            .Select(j => Path.GetFileName(j.CurrentPath)).Order(StringComparer.Ordinal).ToArray();
        _output.WriteLine($"[preview] dry={string.Join(',', previewed)} live={string.Join(',', delivered)}");
        delivered.Should().Equal("01_f.bin", "02_b.bin", "03_a.bin", "04_d.bin");
        previewed.Should().Equal(delivered);
    }

    [Fact]
    public async Task Missing_metadata_key_is_empty_live_and_unresolved_in_preview()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTestImage(Path.Combine(input, "sub1", "a.jpg"));
        TestFileFactory.CreateTestImage(Path.Combine(input, "sub2", "a.jpg"));
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, recursive = true })
            .AddTransform("MetadataExtract", new { keys = new[] { "EXIF:DateTaken" } })
            .AddTransform("RenamePattern", new { pattern = "{meta:EXIF:DateTaken}_{name}{ext}" })
            .AddOutput("FolderOutput", new { path = dir.OutputPath })
            .Build();

        ExecutionResult dry = await CreateRunner(dir.StagingRoot).RunAsync(graph, dryRun: true);
        ExecutionResult live = await CreateRunner(dir.StagingRoot).RunAsync(graph);

        int unresolved = dry.Jobs.Count(j => j.PreviewMarker == PreviewMarker.Unresolved);
        _output.WriteLine($"[preview] unresolved={unresolved}");
        live.Jobs.Where(j => j.Status == FileJobStatus.Succeeded).Select(j => Path.GetFileName(j.CurrentPath))
            .Should().BeEquivalentTo("_a.jpg", "_a_1.jpg");
        unresolved.Should().Be(2);
    }

    /// <summary>
    /// Keys each job by its original and its place among that original's jobs, ordered by destination: a branching
    /// pipeline has one job per branch, so the nth preview of a file is compared with its nth delivery.
    /// </summary>
    private static Dictionary<(string Original, int Branch), FileJob> ByOriginalAndBranch(IEnumerable<FileJob> jobs, Func<FileJob, string?> destination) =>
        jobs.GroupBy(j => j.OriginalPath, StringComparer.Ordinal)
            .SelectMany(g => g.OrderBy(destination, StringComparer.Ordinal).Select((job, branch) => (Key: (g.Key, branch), Job: job)))
            .ToDictionary(p => p.Key, p => p.Job);

    /// <summary>True when the run delivered the file or found it already there.</summary>
    private static bool IsInPlace(FileJob job) => job.Status == FileJobStatus.Succeeded || job.AlreadyThere;

    /// <summary>The destination FolderOutput logged for the job in a dry run, or null when it reached no output.</summary>
    private static string? PreviewPath(FileJob job) =>
        job.NodeLog.Select(line => DryRunDestination().Match(line)).Where(m => m.Success).Select(m => m.Groups["path"].Value).LastOrDefault();

    /// <summary>Fills the output folder with every name a live run produces, then loads the row to replace them with backups.</summary>
    private static async Task PrepopulateOutputAsync(string row, TempDirectory dir, string root)
    {
        string scratch = Path.Combine(dir.Path, "scratch");
        PreviewPipelineRows.CreateFixture(Path.Combine(scratch, "input"));
        await CreateRunner(dir.StagingRoot).RunAsync(await PreviewPipelineRows.LoadAsync(row, scratch));

        string scratchOutput = Path.Combine(scratch, "output");
        string[] produced = Directory.Exists(scratchOutput)
            ? Directory.GetFiles(scratchOutput, "*", SearchOption.AllDirectories)
            : [];
        produced.Should().NotBeEmpty("a live run must produce the names the preview meets");
        foreach (string file in produced)
        {
            string target = Path.Combine(root, "output", Path.GetRelativePath(scratchOutput, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static async Task<PipelineGraph> LoadReplacingAsync(string row, string root)
    {
        PipelineGraph graph = await PreviewPipelineRows.LoadAsync(row, root);
        foreach (NodeDefinition node in graph.Nodes.Where(n => string.Equals(n.TypeKey, "FolderOutput", StringComparison.Ordinal)))
        {
            node.Config["overwrite"] = JsonSerializer.SerializeToElement(true);
            node.Config["enableBackup"] = JsonSerializer.SerializeToElement(true);
        }

        return graph;
    }

    private static PipelineRunner CreateRunner(string stagingRoot) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: stagingRoot);

    [GeneratedRegex(@"^FolderOutput: (→ '(?<path>.+)' \([^)]*\)|'(?<path>.+)' already exists; compared when the run starts) \[dry-run\]$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DryRunDestination();
}
