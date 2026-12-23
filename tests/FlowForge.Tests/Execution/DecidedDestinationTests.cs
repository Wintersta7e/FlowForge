using System.Text.Json;
using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>
/// A job says where its output decided to put it, also when writing it then failed, and says nothing while no output
/// has decided.
/// </summary>
public class DecidedDestinationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delivered_and_already_there_files_name_their_destination_and_dropped_ones_none(bool dryRun)
    {
        using var dir = new TempDirectory();
        dir.CreateFiles(Path.Combine("in", "a.txt"), Path.Combine("in", "b.log"));
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(dir.Path, "in") })
            .AddTransform("Filter", new { conditions = new[] { new { field = "extension", @operator = "equals", value = ".txt" } } })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "copy" })
            .Build();
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, maxConcurrency: 1, stagingRoot: dir.StagingRoot);

        ExecutionResult first = await runner.RunAsync(graph, dryRun);

        var destinations = first.Jobs.ToDictionary(job => Path.GetFileName(job.OriginalPath), job => job.DestinationPath, StringComparer.Ordinal);
        destinations["a.txt"].Should().Be(Path.Combine(dir.OutputPath, "a.txt"));
        destinations["b.log"].Should().BeNull("a filter dropped it before any output saw it");
        if (!dryRun)
        {
            ExecutionResult second = await runner.RunAsync(graph, dryRun);
            FileJob there = second.Jobs.Single(job => job.AlreadyThere);
            there.DestinationPath.Should().Be(Path.Combine(dir.OutputPath, "a.txt"));
        }
    }

    [Fact]
    public async Task A_delivery_that_fails_keeps_the_destination_it_was_meant_for()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles(Path.Combine("in", "a.txt"));
        string destination = Path.Combine(dir.OutputPath, "a.txt");

        FileJob job = await RunIntoAsync(dir, new ScriptedOutput(() => new DestinationClaim(destination, ClaimKind.New, BackupPath: null)));

        job.Status.Should().Be(FileJobStatus.Failed);
        job.DestinationPath.Should().Be(destination);
    }

    [Fact]
    public async Task A_refused_file_has_no_destination()
    {
        using var dir = new TempDirectory();
        dir.CreateFiles(Path.Combine("in", "a.txt"));

        FileJob job = await RunIntoAsync(dir, new ScriptedOutput(() => throw new IOException("no room")));

        job.Status.Should().Be(FileJobStatus.Failed);
        job.DestinationPath.Should().BeNull();
    }

    private static async Task<FileJob> RunIntoAsync(TempDirectory dir, ScriptedOutput output)
    {
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register<ScriptedOutput>(output.TypeKey, () => output, "Scripted Output", NodeCategory.Output, () => []);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(dir.Path, "in") })
            .AddOutput(output.TypeKey, new { })
            .Build();
        var runner = new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, maxConcurrency: 1, stagingRoot: dir.StagingRoot);
        return (await runner.RunAsync(graph, dryRun: false)).Jobs.Single();
    }

    /// <summary>Claims as told, and then always fails to write.</summary>
    private sealed class ScriptedOutput(Func<DestinationClaim> claim) : IOutputNode
    {
        public string TypeKey => "ScriptedOutput";

        public bool MovesOriginals => false;

        public string? ReplacesFilesIn => null;

        public void Configure(IDictionary<string, JsonElement> config)
        {
        }

        public Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default) =>
            Task.FromResult<DestinationClaim?>(claim());

        public Task ConsumeAsync(FileJob job, DestinationClaim? claimed, RunContext context, CancellationToken ct = default) =>
            Task.FromException(new IOException("the disk is full"));
    }
}
