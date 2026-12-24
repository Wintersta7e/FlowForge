using System.Globalization;
using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>How many of a Filter's conditions must be true, and where a date condition draws its line.</summary>
public class FilterMatchTests
{
    private const string TwoConditions = """[{"field":"extension","operator":"equals","value":".jpg"},{"field":"size","operator":"greaterthan","value":"1KB"}]""";

    private static readonly DateTime Midnight = new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null, "big.jpg")]
    [InlineData("null", "big.jpg")]
    [InlineData("\"\"", "big.jpg")]
    [InlineData("\"all\"", "big.jpg")]
    [InlineData("\"ANY\"", "small.jpg, big.jpg, big.txt")]
    [InlineData("\"none\"", "small.txt")]
    public async Task Match_says_how_many_conditions_must_be_true(string? match, string kept)
    {
        using var dir = new TempDirectory();
        List<string> files = MakeFiles(dir);

        (await KeptAsync(match, TwoConditions, files)).Should().Equal(kept.Split(", "));
    }

    /// <summary>Whatever the conditions say, a file is kept by exactly one of "any" and "none".</summary>
    [Theory]
    [InlineData(TwoConditions)]
    [InlineData("""[{"field":"modifiedAt","operator":"greaterthan","value":"2026-05-01"}]""")]
    [InlineData("""[{"field":"modifiedAt","operator":"lessthan","value":"2026-05-01"},{"field":"filename","operator":"matches","value":"^b.*t$"}]""")]
    [InlineData("""[{"field":"filename","operator":"notequals","value":"big.jpg"},{"field":"filename","operator":"notequals","value":"big.txt"}]""")]
    [InlineData("""[{"field":"extension","operator":"equals","value":".none"}]""")]
    public async Task Any_and_none_share_out_all_files(string conditions)
    {
        using var dir = new TempDirectory();
        List<string> files = MakeFiles(dir);
        List<string> any = await KeptAsync("\"any\"", conditions, files);
        List<string> none = await KeptAsync("\"none\"", conditions, files);

        any.Concat(none).Should().BeEquivalentTo(files.Select(Path.GetFileName));
    }

    /// <summary>A picture a dry run did not rewrite has another size in the run, so what the size decides is open either way.</summary>
    [Theory]
    [InlineData("\"all\"", false)]
    [InlineData("\"any\"", true)]
    [InlineData("\"none\"", false)]
    public async Task Dry_run_leaves_a_size_it_cannot_know_open(string match, bool kept)
    {
        using var dir = new TempDirectory();
        string small = MakeFiles(dir)[0];
        FilterNode node = Configured(match, TwoConditions);
        FileJob job = JobFor(small);
        job.PreviewMarker = PreviewMarker.CheckedAtRun;

        (await node.TransformAsync(job, TestRunContext.Dry())).Any().Should().Be(kept);
        job.PreviewMarker.Should().Be(PreviewMarker.Unresolved);
    }

    /// <summary>
    /// An image step works on a copy, which is new and usually smaller. The dates asked for are the original's all the
    /// same, which a dry run knows too; the size is the copy's.
    /// </summary>
    [Theory]
    [InlineData("createdAt", null)]
    [InlineData("modifiedAt", null)]
    [InlineData("size", PreviewMarker.Unresolved)]
    public async Task Filter_after_an_image_step_reads_the_originals_dates_and_the_new_size(string field, PreviewMarker? doubt)
    {
        using var dir = new TempDirectory();
        string original = Path.Combine(dir.Path, "in", "photo.jpg");
        TestFileFactory.CreateTestImage(original, 400, 400);
        File.SetLastWriteTimeUtc(original, Midnight);
        var info = new FileInfo(original);
        DateTime moment = field is "createdAt" ? info.CreationTimeUtc : info.LastWriteTimeUtc;
        object[] conditions = field is "size"
            ? [new { field, @operator = "lessthan", value = info.Length.ToString(CultureInfo.InvariantCulture) }]
            :
            [
                new { field, @operator = "greaterthan", value = moment.ToString("O", CultureInfo.InvariantCulture) },
                new { field, @operator = "lessthan", value = moment.AddTicks(1).ToString("O", CultureInfo.InvariantCulture) },
            ];
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(dir.Path, "in") })
            .AddTransform("ImageResize", new { width = 20 })
            .AddTransform("Filter", new { conditions })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "copy" })
            .Build();
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, maxConcurrency: 1, stagingRoot: dir.StagingRoot);

        FileJob forecast = (await runner.RunAsync(graph, dryRun: true)).Jobs.Single();
        FileJob job = (await runner.RunAsync(graph, dryRun: false)).Jobs.Single();

        job.Status.Should().Be(FileJobStatus.Succeeded, job.ErrorMessage);
        (forecast.PreviewMarker is PreviewMarker.Unresolved).Should().Be(doubt is PreviewMarker.Unresolved);
        if (doubt is null)
        {
            forecast.Status.Should().Be(job.Status, "a dry run reads the same dates");
        }
    }

    /// <summary>A pattern that runs out of time decides nothing, so neither "any" nor "none" lets the file pass.</summary>
    [Theory]
    [InlineData("\"any\"")]
    [InlineData("\"none\"")]
    public async Task Pattern_that_runs_out_of_time_fails_the_file(string match)
    {
        FilterNode node = Configured(match, """[{"field":"filename","operator":"matches","value":"^(?<g>a+)+$"}]""");
        FileJob job = JobFor(Path.Combine(Path.GetTempPath(), new string('a', 50) + "!.txt"));

        (await node.TransformAsync(job, TestRunContext.Dry())).Should().BeEmpty();
        job.Status.Should().Be(FileJobStatus.Failed);
    }

    /// <summary>"From" a day and "before" it split every set of files, the one dated exactly at midnight included.</summary>
    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task From_a_day_starts_with_its_first_moment(int seconds, bool from)
    {
        using var dir = new TempDirectory();
        string file = MakeFiles(dir)[0];
        File.SetLastWriteTimeUtc(file, Midnight.AddSeconds(seconds));

        (await KeptAsync(null, """[{"field":"modifiedAt","operator":"greaterthan","value":"2026-05-01"}]""", [file])).Should().HaveCount(from ? 1 : 0);
        (await KeptAsync(null, """[{"field":"modifiedAt","operator":"lessthan","value":"2026-05-01"}]""", [file])).Should().HaveCount(from ? 0 : 1);
    }

    [Theory]
    [InlineData("\"any\"")]
    [InlineData("\"none\"")]
    public void Empty_list_is_refused_unless_all_must_be_true(string match)
    {
        Action act = () => Configured(match, "[]");

        act.Should().Throw<NodeConfigurationException>().WithMessage($"Filter: {match} needs something under 'conditions'. Add a condition, or choose \"all\".");
    }

    [Fact]
    public async Task Empty_list_passes_everything_when_all_must_be_true()
    {
        using var dir = new TempDirectory();
        List<string> files = MakeFiles(dir);

        (await KeptAsync("\"all\"", "[]", files)).Should().HaveCount(files.Count);
    }

    [Theory]
    [InlineData("\"some\"", "some")]
    [InlineData("2", "2")]
    public void Unknown_match_is_refused(string match, string quoted)
    {
        Action act = () => Configured(match, TwoConditions);

        act.Should().Throw<NodeConfigurationException>()
            .WithMessage($"Filter: '{quoted}' is not on the list. Pick all, any or none under How many must be true ('match' in the pipeline file).");
    }

    /// <summary>What <see cref="FilterNode.Check"/> says of a condition is what a run does with it.</summary>
    [Theory]
    [InlineData("""{"field":"size","operator":"greaterThan","value":"10MB","note":1}""", FilterFinding.None)]
    [InlineData("""{"field":"size","operator":"equals","value":"10MB"}""", FilterFinding.None)]
    [InlineData("""{"field":"Extension","operator":"equals","value":"jpg"}""", FilterFinding.EndingWithoutDot)]
    [InlineData("""{"field":"extension","operator":"contains","value":"jpg"}""", FilterFinding.None)]
    [InlineData("""{"operator":"equals","value":".jpg"}""", FilterFinding.FieldMissing)]
    [InlineData("""{"field":"extension","operator":null,"value":".jpg"}""", FilterFinding.OperatorMissing)]
    [InlineData("""{"field":"size","operator":"lessthan","value":1000}""", FilterFinding.ValueMissing)]
    [InlineData("""{"field":"width","operator":"greaterthan","value":"4000"}""", FilterFinding.FieldUnknown)]
    [InlineData("""{"field":"size","operator":"bigger","value":"4000"}""", FilterFinding.OperatorUnknown)]
    [InlineData("""{"field":"size","operator":"greaterthan","value":"10 apples"}""", FilterFinding.NotASize)]
    [InlineData("""{"field":"createdAt","operator":"lessthan","value":"01.05.2026"}""", FilterFinding.NotADate)]
    [InlineData("""{"field":"filename","operator":"matches","value":"("}""", FilterFinding.NotAPattern)]
    public void Check_and_run_agree(string condition, FilterFinding expected)
    {
        FilterNode.Check(JsonSerializer.Deserialize<JsonElement>(condition)).Should().Be(expected);
        Action act = () => Configured(null, $"[{condition}]");
        if (expected is FilterFinding.None or FilterFinding.EndingWithoutDot)
        {
            act.Should().NotThrow();
        }
        else
        {
            act.Should().Throw<NodeConfigurationException>();
        }
    }

    private static FilterNode Configured(string? match, string conditions)
    {
        var config = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["conditions"] = JsonSerializer.Deserialize<JsonElement>(conditions) };
        if (match is not null)
        {
            config["match"] = JsonSerializer.Deserialize<JsonElement>(match);
        }

        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(config);
        return node;
    }

    private static async Task<List<string>> KeptAsync(string? match, string conditions, IEnumerable<string> files)
    {
        FilterNode node = Configured(match, conditions);
        using RunContext context = TestRunContext.Live();
        var kept = new List<string>();
        foreach (string file in files)
        {
            kept.AddRange((await node.TransformAsync(JobFor(file), context)).Select(job => job.FileName));
        }

        return kept;
    }

    private static List<string> MakeFiles(TempDirectory dir)
    {
        var files = new List<string>();
        foreach ((string name, int bytes) in new[] { ("small.jpg", 10), ("big.jpg", 5000), ("small.txt", 10), ("big.txt", 5000) })
        {
            string path = Path.Combine(dir.Path, name);
            File.WriteAllBytes(path, new byte[bytes]);
            File.SetLastWriteTimeUtc(path, name.EndsWith(".jpg", StringComparison.Ordinal) ? Midnight : Midnight.AddDays(-1));
            files.Add(path);
        }

        return files;
    }

    private static FileJob JobFor(string path) => new() { OriginalPath = path, CurrentPath = path, ContentPath = path };
}
