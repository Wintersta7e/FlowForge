using System.Text.Json;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Cli;

public class CliSecondRunTests
{
    private readonly ITestOutputHelper _output;

    public CliSecondRunTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("text", false)]
    [InlineData("text", true)]
    [InlineData("json", false)]
    public async Task Second_run_counts_what_is_there_and_names_the_conflict_in_one_line(string format, bool verbose)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        foreach (string name in new[] { "a.txt", "b.txt", "edited.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(input, name), name);
        }

        string pipeline = Path.Combine(dir.Path, "copy.ffpipe");
        PipelineGraph graph = PipelineBuilder.New("Copy")
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = dir.OutputPath })
            .Build();
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);
        CliRun first = await CliProcess.RunAsync(["run", pipeline], dir.Path, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(input, "edited.txt"), "edited since");

        string[] args = ["run", pipeline, "--format", format, .. verbose ? ["--verbose"] : Array.Empty<string>()];
        CliRun second = await CliProcess.RunAsync(args, dir.Path, CancellationToken.None);

        string all = second.StdOut + second.StdErr;
        string[] refusals = [.. all.Split('\n').Where(l => l.Contains("already exists and differs", StringComparison.Ordinal))];
        int traceLines = all.Split('\n').Count(l => l.TrimStart().StartsWith("at FlowForge.", StringComparison.Ordinal));
        _output.WriteLine($"[cli-twice] {format} verbose={verbose} exits={first.ExitCode},{second.ExitCode} refusal-lines={refusals.Length} trace-lines={traceLines}");
        first.ExitCode.Should().Be(0, first.StdErr);
        second.ExitCode.Should().Be(1, all);
        if (verbose)
        {
            traceLines.Should().BePositive("--verbose shows where a refusal came from");
        }
        else
        {
            traceLines.Should().Be(0, all);
            second.StdErr.Split('\n').Where(l => l.Contains("edited.txt", StringComparison.Ordinal)).Should().Contain(l => l.Contains("differs", StringComparison.Ordinal));
        }

        if (string.Equals(format, "json", StringComparison.Ordinal))
        {
            using var doc = JsonDocument.Parse(second.StdOut);
            doc.RootElement.GetProperty("alreadyThere").GetInt32().Should().Be(2);
            doc.RootElement.GetProperty("skipped").GetInt32().Should().Be(2);
            doc.RootElement.GetProperty("jobs").EnumerateArray().Count(j => j.GetProperty("alreadyThere").GetBoolean()).Should().Be(2);
        }
        else
        {
            second.StdOut.Should().Contain($"{Program.AlreadyThereLabel}: 2").And.Contain("[SKIP] a.txt (already there)");
        }
    }
}
