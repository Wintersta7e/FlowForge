using System.Text.Json;
using Avalonia.Headless.XUnit;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Outputs;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.ViewModels;

/// <summary>Once a run has ended, what became of one original stands together, whatever order the engine finished in.</summary>
[Collection(VisualCollection.Name)]
public sealed class ResultOrderTests
{
    private static readonly string[] Originals = ["a.txt", "b.txt", "c.txt", "d.txt"];

    private readonly ExecutionLogViewModel _log = new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance));

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rows_stand_original_by_original_in_the_order_of_the_outputs(bool dryRun)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        LoadTwoOutputs(fixture);

        await (dryRun ? vm.DryRunCommand : vm.RunCommand).ExecuteAsync(null);

        Rows(vm.ExecutionLog.Entries).Should().Equal(Originals.SelectMany(name => new[]
        {
            $"{name}>{Path.Combine("first", $"small_{name}")}",
            $"{name}>{Path.Combine("second", name)}",
        }));
    }

    [AvaloniaFact]
    public async Task Files_already_there_stand_in_the_same_order()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        LoadTwoOutputs(fixture);
        await vm.RunCommand.ExecuteAsync(null);

        await vm.RunCommand.ExecuteAsync(null);

        vm.ExecutionLog.Entries.Should().BeEmpty();
        Sources(vm.ExecutionLog.WarningEntries).Should().Equal(Originals.SelectMany(name => new[] { name, name }));
    }

    [AvaloniaFact]
    public async Task A_cancelled_run_leaves_its_rows_in_order_too()
    {
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register<IOutputNode>(
            "FolderOutput", () => new HoldingOutput("d.txt"), "Folder Output", NodeCategory.Output, () => FolderOutputNode.ConfigSchema);
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync(registry);
        MainWindowViewModel vm = fixture.ViewModel;
        LoadTwoOutputs(fixture);
        vm.ExecutionLog.Entries.CollectionChanged += (_, _) =>
        {
            if (vm.ExecutionLog.Entries.Count == 7 && vm.CancelCommand.CanExecute(null))
            {
                vm.CancelCommand.Execute(null);
            }
        };

        await vm.RunCommand.ExecuteAsync(null);

        vm.ExecutionLog.Summary.Should().Be("Execution cancelled.");
        Sources(vm.ExecutionLog.Entries).Should().Equal("a.txt", "a.txt", "b.txt", "b.txt", "c.txt", "c.txt", "d.txt");
    }

    [Fact]
    public async Task The_rows_kept_of_a_long_run_belong_to_its_first_originals()
    {
        BeginRun();
        for (int output = 0; output < 3; output++)
        {
            for (int original = 2999; original >= 0; original--)
            {
                Report(Job(original, output, FileJobStatus.Succeeded));
            }
        }

        await _log.EndRunAsync();

        _log.Succeeded.Should().Be(9000);
        Rows(_log.Entries).Should().Equal(Enumerable.Range(0, 5000).Select(row => $"{Name(row / 3)}>{Path.Combine("out" + (row % 3), Name(row / 3))}"));
    }

    [Fact]
    public async Task Failures_stand_in_order_and_what_ended_the_run_stays_last()
    {
        BeginRun();
        foreach ((int original, int? output) in new (int, int?)[] { (2, 0), (1, 1), (0, null), (1, null), (1, 0) })
        {
            Report(Job(original, output, FileJobStatus.Failed));
        }

        _log.RecordRunError("the disk is gone");
        await _log.EndRunAsync();

        Rows(_log.ErrorEntries).Should().Equal(
            "0000.jpg>no idea",
            $"0001.jpg>{Path.Combine("out0", "0001.jpg")}",
            $"0001.jpg>{Path.Combine("out1", "0001.jpg")}",
            "0001.jpg>no idea",
            $"0002.jpg>{Path.Combine("out0", "0002.jpg")}",
            ">the disk is gone");
    }

    // Two sources may read one folder: it is still the same photo.
    [Fact]
    public async Task An_original_two_sources_found_stands_together()
    {
        BeginRun();
        foreach ((int number, int path) in new[] { (3, 1), (2, 0), (1, 1), (0, 0) })
        {
            FileJob job = Job(path, 0, FileJobStatus.Succeeded);
            job.OriginalNumber = number;
            Report(job);
        }

        await _log.EndRunAsync();

        _log.Entries.Select(row => row.SourceText).Should().Equal("0000.jpg", "0000.jpg", "0001.jpg", "0001.jpg");
    }

    // The list on screen is told once, not once for each row that moves, and not at all when nothing moves.
    [Fact]
    public async Task Putting_rows_in_order_is_one_change_and_none_when_they_are()
    {
        foreach ((int[] arrival, int expectedChanges) in new[] { (new[] { 1, 0, 2 }, 1), ([0, 1, 2], 0) })
        {
            BeginRun();
            foreach (int original in arrival)
            {
                Report(Job(original, 0, FileJobStatus.Succeeded));
            }

            FileJobLogEntryViewModel[] before = [.. _log.Entries];
            int changes = 0;
            _log.Entries.CollectionChanged += (_, _) => changes++;
            await _log.EndRunAsync();

            _log.Entries.Should().BeEquivalentTo(before, options => options.WithoutStrictOrdering(), "the rows are the same ones");
            Sources(_log.Entries).Should().Equal("0000.jpg", "0001.jpg", "0002.jpg");
            changes.Should().Be(expectedChanges);
        }
    }

    private void BeginRun()
    {
        _log.BeginRun();
        _log.ShowPathsBelow(RunFolders.Of(PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.GetTempPath() })
            .AddOutput("FolderOutput", new { path = Path.Combine(Path.GetTempPath(), "out0") })
            .AddOutput("FolderOutput", new { path = Path.Combine(Path.GetTempPath(), "out1") })
            .AddOutput("FolderOutput", new { path = Path.Combine(Path.GetTempPath(), "out2") })
            .Build()));
    }

    private static string Name(int original) => $"{original:0000}.jpg";

    private static FileJob Job(int original, int? output, FileJobStatus status) => new()
    {
        OriginalPath = Path.Combine(Path.GetTempPath(), Name(original)),
        CurrentPath = Path.Combine(Path.GetTempPath(), Name(original)),
        DestinationPath = output is { } number ? Path.Combine(Path.GetTempPath(), "out" + number, Name(original)) : null,
        OriginalNumber = original,
        OutputNumber = output,
        Status = status,
        ErrorMessage = status == FileJobStatus.Failed ? "no idea" : null,
    };

    private void Report(FileJob job) => _log.ReportProgressEvent(new FileProcessed(job));

    // Source and destination, or the reason when no output got the file.
    private static IEnumerable<string> Rows(IEnumerable<FileJobLogEntryViewModel> rows) => rows.Select(row => $"{row.SourceText}>{row.DestinationText ?? row.Reason}");

    private static IEnumerable<string> Sources(IEnumerable<FileJobLogEntryViewModel> rows) => rows.Select(row => row.SourceText);

    // The pipes are listed the other way round than the outputs, and the first output has a step before it.
    private static void LoadTwoOutputs(MainWindowFixture fixture)
    {
        fixture.Temp.CreateFiles([.. Originals.Reverse().Select(name => Path.Combine("in", name))]);
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = Path.Combine(fixture.Temp.Path, "in") });
        NodeDefinition first = PipelineBuilder.Node("FolderOutput", new { path = Path.Combine(fixture.Temp.OutputPath, "first") });
        NodeDefinition second = PipelineBuilder.Node("FolderOutput", new { path = Path.Combine(fixture.Temp.OutputPath, "second") });
        NodeDefinition rename = PipelineBuilder.Node("RenameAddAffix", new { prefix = "small_" });
        var graph = new PipelineGraph { Name = "Two outputs", Nodes = [source, first, second, rename] };
        foreach ((NodeDefinition from, NodeDefinition to) in new[] { (source, second), (source, rename), (rename, first) })
        {
            graph.Connections.Add(new Connection { FromNode = from.Id, ToNode = to.Id });
        }

        fixture.ViewModel.Editor.LoadGraph(graph, fixture.ViewModel.Registry).Should().Be(0);
    }

    // Delivers as usual, but keeps one unchanged name waiting until the run is cancelled.
    private sealed class HoldingOutput(string held) : IOutputNode
    {
        private readonly FolderOutputNode _output = new(NullLogger<FolderOutputNode>.Instance);

        public string TypeKey => _output.TypeKey;

        public bool MovesOriginals => _output.MovesOriginals;

        public string? ReplacesFilesIn => _output.ReplacesFilesIn;

        public void Configure(IDictionary<string, JsonElement> config) => _output.Configure(config);

        public Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default) =>
            _output.ClaimDestinationAsync(job, context, ct);

        public async Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default)
        {
            if (string.Equals(job.FileName, held, StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            await _output.ConsumeAsync(job, claim, context, ct);
        }
    }
}
