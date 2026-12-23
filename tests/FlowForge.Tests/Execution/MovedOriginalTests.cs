using System.Collections.Concurrent;
using System.Globalization;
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

/// <summary>When a run may delete a moved original: once, after the last delivery of every branch of every discovery of it.</summary>
public class MovedOriginalTests
{
    private readonly ITestOutputHelper _output;

    public MovedOriginalTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Original_two_sources_reach_by_two_paths_is_kept_when_either_branch_fails(bool linkedBranchFails)
    {
        using var dir = new TempDirectory();
        LinkedSources sources = await LinkedSources.CreateAsync(dir, "f.txt");
        string moved = CreateFolder(dir, "moved");
        NodeDefinition move = PipelineBuilder.Node("FolderOutput", new { path = moved, mode = "move" });
        NodeDefinition failing = PipelineBuilder.Node(ThrowingOutputNode.RegisteredTypeKey, new { });
        var graph = new PipelineGraph
        {
            Nodes = { sources.Direct, sources.Linked, move, failing },
            Connections =
            {
                Wire(sources.Direct, linkedBranchFails ? move : failing),
                Wire(sources.Linked, linkedBranchFails ? failing : move),
            },
        };

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 1).RunAsync(graph);

        bool kept = File.Exists(sources.File("f.txt"));
        _output.WriteLine($"[two-paths] linked-branch-fails={linkedBranchFails} succeeded={result.Succeeded} failed={result.Failed} original-kept={kept}");
        result.Succeeded.Should().Be(1);
        result.Failed.Should().Be(1);
        kept.Should().BeTrue("one branch of the file was never delivered");
        (await File.ReadAllTextAsync(sources.File("f.txt"))).Should().Be("content of f.txt");
    }

    [Fact]
    public async Task Original_two_sources_reach_by_two_paths_is_deleted_only_after_both_deliveries()
    {
        using var dir = new TempDirectory();
        LinkedSources sources = await LinkedSources.CreateAsync(dir, "f.txt");
        string first = CreateFolder(dir, "first");
        string second = CreateFolder(dir, "second");
        NodeDefinition toFirst = PipelineBuilder.Node("FolderOutput", new { path = first, mode = "move" });
        NodeDefinition toSecond = PipelineBuilder.Node("FolderOutput", new { path = second, mode = "copy" });
        var graph = new PipelineGraph
        {
            Nodes = { sources.Direct, sources.Linked, toFirst, toSecond },
            Connections = { Wire(sources.Direct, toFirst), Wire(sources.Linked, toSecond) },
        };
        var progress = new RecordingProgress(sources.File("f.txt"));

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 1).RunAsync(graph, progress: progress);

        string errors = Errors(result);
        _output.WriteLine($"[two-paths] succeeded={result.Succeeded} original-present-after-each={string.Join(',', progress.PresentAfterEach)} completing={progress.Completing} total={result.TotalFiles} errors=[{errors}]");
        result.Succeeded.Should().Be(2, errors);
        (await File.ReadAllTextAsync(Path.Combine(first, "f.txt"))).Should().Be("content of f.txt");
        (await File.ReadAllTextAsync(Path.Combine(second, "f.txt"))).Should().Be("content of f.txt");
        progress.PresentAfterEach.Should().Equal(true, false);
        progress.Completing.Should().Be(result.TotalFiles).And.Be(2);
    }

    [Fact]
    public async Task Same_file_from_two_sources_is_one_original_to_delete_and_two_to_count()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string original = Path.Combine(input, "f.txt");
        await File.WriteAllTextAsync(original, "ORIGINAL");
        string output = CreateFolder(dir, "out");
        NodeDefinition one = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition two = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition move = PipelineBuilder.Node("FolderOutput", new { path = output, mode = "move" });
        var graph = new PipelineGraph
        {
            Nodes = { one, two, move },
            Connections = { Wire(one, move), Wire(two, move) },
        };
        var progress = new RecordingProgress(original);

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 1).RunAsync(graph, progress: progress);

        _output.WriteLine($"[same-path] succeeded={result.Succeeded} original-present-after-each={string.Join(',', progress.PresentAfterEach)} completing={progress.Completing} total={result.TotalFiles}");
        result.Succeeded.Should().Be(2, Errors(result));
        progress.PresentAfterEach.Should().Equal(true, false);
        progress.Completing.Should().Be(result.TotalFiles).And.Be(2);
        Directory.GetFiles(output).Select(f => Path.GetFileName(f)).Should().BeEquivalentTo("f.txt", "f_1.txt");
    }

    [Theory]
    [InlineData(StrayBranchTransform.Ending.ReturnsTheJobOnly)]
    [InlineData(StrayBranchTransform.Ending.ReturnsTheBranchOnly)]
    [InlineData(StrayBranchTransform.Ending.ReturnsNothing)]
    [InlineData(StrayBranchTransform.Ending.Throws)]
    public async Task Branch_a_node_never_returns_keeps_the_original_and_still_completes_the_count(StrayBranchTransform.Ending ending)
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string original = Path.Combine(input, "f.txt");
        await File.WriteAllTextAsync(original, "ORIGINAL");
        string output = CreateFolder(dir, "out");
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(StrayBranchTransform.RegisteredTypeKey, () => new StrayBranchTransform(ending), "Stray Branch", NodeCategory.Transform, () => []);

        // The second output is there so that the original is delivered by a move whatever the node does.
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition stray = PipelineBuilder.Node(StrayBranchTransform.RegisteredTypeKey, new { });
        NodeDefinition afterStray = PipelineBuilder.Node("FolderOutput", new { path = output, mode = "move" });
        NodeDefinition beside = PipelineBuilder.Node("FolderOutput", new { path = CreateFolder(dir, "beside"), mode = "move" });
        var graph = new PipelineGraph
        {
            Nodes = { source, stray, afterStray, beside },
            Connections = { Wire(source, stray), Wire(stray, afterStray), Wire(source, beside) },
        };
        var progress = new RecordingProgress(original);

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: 1, registry).RunAsync(graph, progress: progress);

        _output.WriteLine($"[stray-branch] {ending}: succeeded={result.Succeeded} failed={result.Failed} skipped={result.Skipped} completing={progress.Completing} total={result.TotalFiles} original-kept={File.Exists(original)}");
        result.Succeeded.Should().BeGreaterThan(0, Errors(result));
        File.Exists(original).Should().BeTrue("a branch of the file was never delivered");
        progress.Completing.Should().Be(result.TotalFiles).And.Be(1);
    }

    /// <summary>
    /// Three outputs, every delivery released at once, and some files found by a second source: by the same path or
    /// through a linked folder. The third output fails one delivery of every fourth file.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Originals_are_deleted_only_after_their_last_delivery_when_all_branches_end_together(bool secondSourceIsLinked)
    {
        const int single = 60;
        const int shared = 60;
        const int outputs = 3;
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string[] names =
        [
            .. Enumerable.Range(0, single).Select(i => $"single{i:000}.txt"),
            .. Enumerable.Range(0, shared).Select(i => $"shared{i:000}.txt"),
        ];
        foreach (string name in names)
        {
            await File.WriteAllTextAsync(Path.Combine(input, name), $"content of {name}");
        }

        var failing = names.Where((_, i) => i % 4 == 0).ToHashSet(StringComparer.Ordinal);
        string secondRoot = input;
        if (secondSourceIsLinked)
        {
            secondRoot = Path.Combine(dir.Path, "alias");
            await LinkFactory.CreateDirectoryLinkAsync(secondRoot, input);
        }

        int discoveries = single + (2 * shared);
        var gate = new DeliveryGate(discoveries * outputs, failing);
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(GatedOutput.RegisteredTypeKey, () => new GatedOutput(gate), "Gated Output", NodeCategory.Output, () => []);
        NodeDefinition all = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition again = PipelineBuilder.Node("FolderInput", new { path = secondRoot, filter = "shared*.txt" });
        string[] folders = Enumerable.Range(0, outputs).Select(i => CreateFolder(dir, $"out{i}")).ToArray();
        NodeDefinition moveA = PipelineBuilder.Node(GatedOutput.RegisteredTypeKey, new { path = folders[0], mode = "move" });
        NodeDefinition moveB = PipelineBuilder.Node(GatedOutput.RegisteredTypeKey, new { path = folders[1], mode = "move" });
        NodeDefinition copy = PipelineBuilder.Node(GatedOutput.RegisteredTypeKey, new { path = folders[2], mode = "copy" });
        var graph = new PipelineGraph
        {
            Nodes = { all, again, moveA, moveB, copy },
            Connections =
            {
                Wire(all, moveA), Wire(all, moveB), Wire(all, copy),
                Wire(again, moveA), Wire(again, moveB), Wire(again, copy),
            },
        };
        var progress = new RecordingProgress(watched: null);

        ExecutionResult result = await CreateRunner(dir, maxConcurrency: discoveries * outputs, registry).RunAsync(graph, progress: progress);

        string[] left = Directory.GetFiles(input).Select(f => Path.GetFileName(f)).ToArray();
        _output.WriteLine(
            $"[stress] linked={secondSourceIsLinked} originals={names.Length} discoveries={result.TotalFiles} deliveries={result.Succeeded} failed={result.Failed} "
            + $"deleted={names.Length - left.Length} kept={left.Length} gone-too-early={gate.GoneTooEarly.Count} completing={progress.Completing}");
        gate.GoneTooEarly.Should().BeEmpty();
        result.TotalFiles.Should().Be(discoveries);
        result.Failed.Should().Be(failing.Count, Errors(result));
        result.Succeeded.Should().Be((discoveries * outputs) - failing.Count);
        left.Should().BeEquivalentTo(failing);
        foreach (string name in left)
        {
            (await File.ReadAllTextAsync(Path.Combine(input, name))).Should().Be($"content of {name}");
        }

        progress.Completing.Should().Be(discoveries);
        folders.Sum(folder => Directory.GetFiles(folder).Length).Should().Be(result.Succeeded);
    }

    private static string CreateFolder(TempDirectory dir, string name)
    {
        string path = Path.Combine(dir.Path, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static PipelineRunner CreateRunner(TempDirectory dir, int maxConcurrency, NodeRegistry? registry = null)
    {
        if (registry is null)
        {
            registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
            registry.Register(ThrowingOutputNode.RegisteredTypeKey, () => new ThrowingOutputNode(), "Throwing Output", NodeCategory.Output, () => []);
        }

        return new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, maxConcurrency, dir.StagingRoot);
    }

    private static Connection Wire(NodeDefinition from, NodeDefinition to) => new() { FromNode = from.Id, ToNode = to.Id };

    private static string Errors(ExecutionResult result) =>
        string.Join("; ", result.Jobs.Select(j => j.ErrorMessage).OfType<string>().Take(5));

    /// <summary>One folder read by two sources: by its own path, and through a link to it.</summary>
    private sealed record LinkedSources(string Folder, NodeDefinition Direct, NodeDefinition Linked)
    {
        public static async Task<LinkedSources> CreateAsync(TempDirectory dir, params string[] names)
        {
            string folder = CreateFolder(dir, "in");
            foreach (string name in names)
            {
                await System.IO.File.WriteAllTextAsync(Path.Combine(folder, name), $"content of {name}");
            }

            string alias = Path.Combine(dir.Path, "alias");
            await LinkFactory.CreateDirectoryLinkAsync(alias, folder);
            return new LinkedSources(
                folder,
                PipelineBuilder.Node("FolderInput", new { path = folder }),
                PipelineBuilder.Node("FolderInput", new { path = alias }));
        }

        public string File(string name) => Path.Combine(Folder, name);
    }

    /// <summary>Counts completed originals and notes after each finished file whether the watched one is still there.</summary>
    private sealed class RecordingProgress(string? watched) : IProgress<PipelineProgressEvent>
    {
        private readonly Lock _sync = new();

        public int Completing { get; private set; }

        public List<bool> PresentAfterEach { get; } = [];

        public void Report(PipelineProgressEvent value)
        {
            if (value is not FileProcessed processed)
            {
                return;
            }

            lock (_sync)
            {
                Completing += processed.CompletesOriginal ? 1 : 0;
                if (watched is not null)
                {
                    PresentAfterEach.Add(File.Exists(watched));
                }
            }
        }
    }

    /// <summary>Holds every delivery until all of them have started, then lets them go together.</summary>
    private sealed class DeliveryGate(int deliveries, IReadOnlySet<string> failing)
    {
        private readonly TaskCompletionSource _allStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<string, bool> _failed = new(StringComparer.Ordinal);
        private int _started;

        public ConcurrentBag<string> GoneTooEarly { get; } = [];

        public Task WaitForAllAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref _started) == deliveries)
            {
                _allStarted.SetResult();
            }

            return _allStarted.Task.WaitAsync(TimeSpan.FromMinutes(2), ct);
        }

        /// <summary>True once for each file whose copy must fail.</summary>
        public bool FailsNow(string name) => failing.Contains(name) && _failed.TryAdd(name, true);

        public void Check(FileJob job, string moment)
        {
            if (!File.Exists(job.OriginalPath))
            {
                GoneTooEarly.Add(string.Create(CultureInfo.InvariantCulture, $"{job.OriginalPath} {moment} its delivery"));
            }
        }
    }

    /// <summary>A folder output whose deliveries start together and check that the original outlives each of them.</summary>
    private sealed class GatedOutput(DeliveryGate gate) : IOutputNode
    {
        public const string RegisteredTypeKey = "GatedOutput";

        private readonly FolderOutputNode _inner = new(NullLogger<FolderOutputNode>.Instance);
        private bool _copies;

        public string TypeKey => RegisteredTypeKey;

        public bool MovesOriginals => _inner.MovesOriginals;

        public string? ReplacesFilesIn => _inner.ReplacesFilesIn;

        public void Configure(IDictionary<string, JsonElement> config)
        {
            _copies = string.Equals(config["mode"].GetString(), "copy", StringComparison.Ordinal);
            _inner.Configure(config);
        }

        public Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default) => _inner.ClaimDestinationAsync(job, context, ct);

        public async Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default)
        {
            await gate.WaitForAllAsync(ct);
            gate.Check(job, "before");
            if (_copies && gate.FailsNow(Path.GetFileName(job.OriginalPath)))
            {
                throw new IOException("simulated delivery failure");
            }

            await _inner.ConsumeAsync(job, claim, context, ct);
            gate.Check(job, "after");
        }
    }

    /// <summary>Makes one branch of each job and leaves it, or the job itself, out of what it returns.</summary>
    public sealed class StrayBranchTransform(StrayBranchTransform.Ending ending) : ITransformNode
    {
        public const string RegisteredTypeKey = "StrayBranch";

        public enum Ending
        {
            ReturnsTheJobOnly,
            ReturnsTheBranchOnly,
            ReturnsNothing,
            Throws,
        }

        public string TypeKey => RegisteredTypeKey;

        public void Configure(IDictionary<string, JsonElement> config)
        {
        }

        public Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
        {
            FileJob branch = context.Branch(job);
            return ending switch
            {
                Ending.ReturnsTheJobOnly => Task.FromResult<IEnumerable<FileJob>>([job]),
                Ending.ReturnsTheBranchOnly => Task.FromResult<IEnumerable<FileJob>>([branch]),
                Ending.ReturnsNothing => Task.FromResult<IEnumerable<FileJob>>([]),
                _ => throw new InvalidOperationException("simulated transform failure"),
            };
        }
    }
}
