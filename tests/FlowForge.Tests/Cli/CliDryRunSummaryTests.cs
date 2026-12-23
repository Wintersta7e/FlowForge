using System.Text.Json;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Cli;

public class CliDryRunSummaryTests
{
    private readonly ITestOutputHelper _output;

    public CliDryRunSummaryTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Dry_run_summary_prints_the_marked_job_count()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTestImage(Path.Combine(input, "one.jpg"));
        TestFileFactory.CreateTestImage(Path.Combine(input, "two.jpg"));
        string pipeline = Path.Combine(dir.Path, "web-export.ffpipe");
        PipelineGraph graph = PipelineBuilder.New("Web export")
            .AddSource("FolderInput", new { path = input, filter = "*.jpg;*.png" })
            .AddTransform("Filter", new { conditions = new[] { new { field = "extension", @operator = "equals", value = ".jpg" } } })
            .AddTransform("ImageResize", new { width = 1920, mode = "max" })
            .AddTransform("ImageConvert", new { format = "webp" })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "copy" })
            .Build();
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);

        CliRun run = await CliProcess.RunAsync(["run", pipeline, "--dry-run"], dir.Path, CancellationToken.None);

        string[] lines = (run.StdOut + Environment.NewLine + run.StdErr).Split(Environment.NewLine);
        string? marked = lines.FirstOrDefault(l => l.Contains(Program.MarkedCountLabel, StringComparison.Ordinal));
        _output.WriteLine($"[cli] exit={run.ExitCode} marked='{marked}'");
        run.ExitCode.Should().Be(0, run.StdErr);
        marked.Should().NotBeNull("stdout:{0}{1}", Environment.NewLine, run.StdOut);
        marked.Should().EndWith(": 2");
        lines.Should().Contain($"  {Program.OriginalsLabel}: 0 (0 more {Program.UndecidedLabel})");
    }

    /// <summary>The same files as text and as JSON: one original goes, one stays, and one waits for a comparison.</summary>
    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    public async Task Dry_run_of_a_move_counts_the_originals_that_go(string format)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        foreach (string name in new[] { "compared.txt", "dropped.log", "goes.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(input, name), name);
        }

        await File.WriteAllTextAsync(Path.Combine(dir.OutputPath, "compared.txt"), "COMPARED.TXT");
        string pipeline = Path.Combine(dir.Path, "move.ffpipe");
        PipelineGraph graph = PipelineBuilder.New("Move")
            .AddSource("FolderInput", new { path = input })
            .AddTransform("Filter", new { conditions = new[] { new { field = "extension", @operator = "equals", value = ".txt" } } })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "move", overwrite = true })
            .Build();
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);

        CliRun run = await CliProcess.RunAsync(["run", pipeline, "--dry-run", "--format", format], dir.Path, CancellationToken.None);

        string summary = $"{Program.OriginalsLabel}: 1 (1 more {Program.UndecidedLabel})";
        _output.WriteLine($"[cli] {format} exit={run.ExitCode} expected='{summary}'");
        run.ExitCode.Should().Be(0, run.StdErr);
        if (string.Equals(format, "json", StringComparison.Ordinal))
        {
            run.StdErr.Should().Contain(summary);
            using var doc = JsonDocument.Parse(run.StdOut);
            doc.RootElement.GetProperty("originalsToDelete").GetInt32().Should().Be(1);
            doc.RootElement.GetProperty("originalsUndecided").GetInt32().Should().Be(1);
        }
        else
        {
            run.StdOut.Should().Contain(summary);
        }
    }

    [Fact]
    public async Task Missing_settings_are_named_together()
    {
        using var dir = new TempDirectory();
        string pipeline = Path.Combine(dir.Path, "empty.ffpipe");
        PipelineGraph graph = PipelineBuilder.New("Empty")
            .AddSource("FolderInput", new { path = string.Empty })
            .AddOutput("FolderOutput", new { path = string.Empty })
            .Build();
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);

        CliRun run = await CliProcess.RunAsync(["run", pipeline, "--dry-run"], dir.Path, CancellationToken.None);

        _output.WriteLine(run.StdErr);
        run.ExitCode.Should().Be(2);
        run.StdErr.Should().Contain("Folder Input: no source folder is set").And.Contain("Folder Output: no destination folder is set");
    }
}
