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

    /// <summary>A dry run says when it did not read the dates of photos, how to have it read them, and which have none.</summary>
    [Theory]
    [InlineData("text", true)]
    [InlineData("text", false)]
    [InlineData("json", true)]
    [InlineData("json", false)]
    public async Task Dry_run_reads_the_dates_of_photos_on_request(string format, bool readDates)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        DatedPhoto.Jpeg(Path.Combine(input, "a.jpg"), "2024:05:06 07:08:09");
        DatedPhoto.Jpeg(Path.Combine(input, "b.jpg"));
        string pipeline = await DatedPipelineAsync(dir, input);

        string[] arguments = ["run", pipeline, "--dry-run", "--verbose", "--format", format, .. readDates ? ["--read-dates"] : Array.Empty<string>()];
        CliRun run = await CliProcess.RunAsync(arguments, dir.Path, CancellationToken.None);

        run.ExitCode.Should().Be(0, run.StdErr);
        string summary = format is "json" ? run.StdErr : run.StdOut;
        summary.Contains(Program.DatesNotReadNote, StringComparison.Ordinal).Should().Be(!readDates);
        summary.Contains("1 without a date taken", StringComparison.Ordinal).Should().Be(readDates);
        (run.StdOut + run.StdErr).Contains("2024-05-06.jpg", StringComparison.Ordinal).Should().Be(readDates);
        if (format is "json")
        {
            using var doc = JsonDocument.Parse(run.StdOut);
            doc.RootElement.GetProperty("datesNotRead").GetBoolean().Should().Be(!readDates);
            doc.RootElement.GetProperty("withoutDateTaken").GetInt32().Should().Be(readDates ? 1 : 0);
        }
    }

    [Fact]
    public async Task Reading_dates_on_request_belongs_to_a_dry_run()
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        DatedPhoto.Jpeg(Path.Combine(input, "a.jpg"));

        CliRun run = await CliProcess.RunAsync(["run", await DatedPipelineAsync(dir, input), "--read-dates"], dir.Path, CancellationToken.None);

        run.ExitCode.Should().Be(2);
        run.StdErr.Should().Contain("--read-dates works only with --dry-run; a run always reads the dates.");
        Directory.GetFiles(dir.OutputPath).Should().BeEmpty();
    }

    private static async Task<string> DatedPipelineAsync(TempDirectory dir, string input)
    {
        string pipeline = Path.Combine(dir.Path, "dated.ffpipe");
        PipelineGraph graph = PipelineBuilder.New("Dated")
            .AddSource("FolderInput", new { path = input })
            .AddTransform("RenamePattern", new { pattern = "{taken}{ext}" })
            .AddOutput("FolderOutput", new { path = dir.OutputPath })
            .Build();
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);
        return pipeline;
    }

    /// <summary>What the run would replace is named beside the file and counted; a real run foretells nothing.</summary>
    [Theory]
    [InlineData(false, "(replaces a file)", ": 1 (0 with a backup)", "replace")]
    [InlineData(true, "(replaces a file, keeps a backup)", ": 1 (1 with a backup)", "replaceWithBackup")]
    public async Task Dry_run_names_the_files_it_would_replace(bool backup, string note, string count, string claim)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "new");
        await File.WriteAllTextAsync(Path.Combine(input, "b.txt"), "new");
        await File.WriteAllTextAsync(Path.Combine(dir.OutputPath, "a.txt"), "older and longer");
        string pipeline = Path.Combine(dir.Path, "copy.ffpipe");
        PipelineGraph graph = PipelineBuilder.New("Copy")
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, overwrite = true, enableBackup = backup })
            .Build();
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);

        CliRun dry = await CliProcess.RunAsync(["run", pipeline, "--dry-run", "--format", "json"], dir.Path, CancellationToken.None);
        CliRun live = await CliProcess.RunAsync(["run", pipeline, "--format", "json"], dir.Path, CancellationToken.None);

        _output.WriteLine(dry.StdErr);
        dry.StdErr.Should().Contain($"[OK] a.txt {note}").And.Contain(Program.ReplacedLabel + count).And.NotContain("b.txt (");
        live.StdErr.Should().Contain("[OK] a.txt").And.NotContain("a file").And.NotContain(Program.ReplacedLabel);
        Claims(dry).Should().Equal(("a.txt", claim), ("b.txt", "new"));
        Claims(live).Should().Equal(("a.txt", null), ("b.txt", null));
    }

    /// <summary>Two files of the size already there: one holds the same bytes, one does not, and only the run finds out.</summary>
    [Theory]
    [InlineData(false, false, "", "", "comparedAtRun")]
    [InlineData(true, false, " (may replace a file)", ", up to 2 more may be replaced", "mayReplace")]
    [InlineData(true, true, " (may replace a file, keeps a backup)", ", up to 2 more may be replaced", "mayReplaceWithBackup")]
    public async Task Dry_run_names_the_files_it_may_replace(bool overwrite, bool backup, string note, string more, string claim)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "one");
        await File.WriteAllTextAsync(Path.Combine(input, "b.txt"), "one");
        await File.WriteAllTextAsync(Path.Combine(dir.OutputPath, "a.txt"), "one");
        await File.WriteAllTextAsync(Path.Combine(dir.OutputPath, "b.txt"), "two");
        string pipeline = Path.Combine(dir.Path, "copy.ffpipe");
        PipelineGraph graph = PipelineBuilder.New("Copy")
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, overwrite, enableBackup = backup })
            .Build();
        await PipelineSerializer.SaveAsync(graph, pipeline, CancellationToken.None);

        CliRun dry = await CliProcess.RunAsync(["run", pipeline, "--dry-run", "--format", "json"], dir.Path, CancellationToken.None);
        CliRun live = await CliProcess.RunAsync(["run", pipeline, "--format", "json"], dir.Path, CancellationToken.None);

        _output.WriteLine(dry.StdErr);
        string[] lines = [.. dry.StdErr.Split('\n').Select(line => line.TrimEnd('\r'))];
        lines.Should().Contain($"  [OK] a.txt{note}").And.Contain($"  [OK] b.txt{note}").And.Contain($"  {Program.ReplacedLabel}: 0 (0 with a backup){more}");
        Claims(dry).Should().Equal(("a.txt", claim), ("b.txt", claim));
        live.StdErr.Should().Contain("a.txt (already there)").And.NotContain("may replace");
        (await File.ReadAllTextAsync(Path.Combine(dir.OutputPath, "b.txt"))).Should().Be(overwrite ? "one" : "two");
        Directory.GetFiles(dir.OutputPath, "*.bak").Should().HaveCount(backup ? 1 : 0);
    }

    private static List<(string Name, string? Claim)> Claims(CliRun run)
    {
        using var doc = JsonDocument.Parse(run.StdOut);
        return doc.RootElement.GetProperty("jobs").EnumerateArray()
            .Select(job => (job.GetProperty("fileName").GetString()!, job.GetProperty("previewClaim").GetString()))
            .OrderBy(job => job.Item1, StringComparer.Ordinal)
            .ToList();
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
