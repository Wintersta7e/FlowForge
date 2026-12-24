using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Cli;

/// <summary>What a run says about its staging folder goes where the command's other log lines go.</summary>
public class CliStagingLogTests
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    private readonly ITestOutputHelper _output;

    public CliStagingLogTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("json")]
    [InlineData("text")]
    public async Task Warning_about_too_little_room_leaves_the_json_readable(string format)
    {
        if (!OperatingSystem.IsLinux())
        {
            _output.WriteLine("[cli-space] skipped: a file larger than the drive needs a sparse file");
            return;
        }

        using var dir = new TempDirectory();
        string data = Directory.CreateDirectory(Path.Combine(dir.Path, "data")).FullName;
        await File.WriteAllTextAsync(Path.Combine(data, "a.txt"), "a");
        long free = StagingSpace.Free(PipelineRunner.DefaultStagingRoot!) ?? throw new InvalidOperationException("The drive does not tell its free space.");
        await using (FileStream huge = File.Create(Path.Combine(data, "huge.bin")))
        {
            huge.SetLength(free + (10 * Gigabyte));
        }

        // The filter drops the huge file, which is all hole, so no byte of it is ever read or copied.
        PipelineGraph graph = PipelineBuilder.New("In place")
            .AddSource("FolderInput", new { path = data })
            .AddTransform("Filter", new { conditions = new[] { new { field = "extension", @operator = "equals", value = ".txt" } } })
            .AddOutput("FolderOutput", new { path = data, overwrite = true })
            .Build();

        CliRun run = await RunAsync(dir, graph, "--format", format);

        string warning = $"in the staging folder '{PipelineRunner.DefaultStagingRoot}'";
        bool json = string.Equals(format, "json", StringComparison.Ordinal);
        run.ExitCode.Should().Be(0, run.StdErr);
        (json ? run.StdErr : run.StdOut).Split(warning).Should().HaveCount(2, "the warning is printed once");
        (json ? run.StdOut : run.StdErr).Should().NotContain(warning);
        if (json)
        {
            using var doc = JsonDocument.Parse(run.StdOut);
            doc.RootElement.GetProperty("totalFiles").GetInt32().Should().Be(2);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Staging_folder_is_named_only_with_verbose_and_beside_the_json(bool verbose)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        TestFileFactory.CreateTestImage(Path.Combine(input, "a.jpg"));
        PipelineGraph graph = PipelineBuilder.New("Convert")
            .AddSource("FolderInput", new { path = input })
            .AddTransform("ImageConvert", new { format = "png" })
            .AddOutput("FolderOutput", new { path = dir.OutputPath })
            .Build();

        CliRun run = await RunAsync(dir, graph, ["--format", "json", .. verbose ? ["--verbose"] : Array.Empty<string>()]);

        run.ExitCode.Should().Be(0, run.StdErr);
        run.StdErr.Contains("This run keeps working copies in the staging folder '", StringComparison.Ordinal).Should().Be(verbose, run.StdErr);
        using var doc = JsonDocument.Parse(run.StdOut);
        doc.RootElement.GetProperty("succeeded").GetInt32().Should().Be(1);
    }

    private async Task<CliRun> RunAsync(TempDirectory dir, PipelineGraph graph, params string[] options)
    {
        string pipeline = Path.Combine(dir.Path, "staging.ffpipe");
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);
        CliRun run = await CliProcess.RunAsync(["run", pipeline, .. options], dir.Path, CancellationToken.None);
        _output.WriteLine($"[cli-staging] exit={run.ExitCode} stderr={run.StdErr}");
        return run;
    }
}
