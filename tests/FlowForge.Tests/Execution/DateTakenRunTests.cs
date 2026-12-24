using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>
/// Photos named after the date they were taken, in a run and in its dry run. The photo a.jpg was taken on 2024-05-06 and
/// its file last changed on 2026-01-05, so a dry run that opens nothing guesses another name than the run gives.
/// </summary>
public class DateTakenRunTests
{
    private const string Taken = "2024:05:06 07:08:09";

    [Theory]
    [InlineData("modified")]
    [InlineData("fail")]
    [InlineData("Fail")]
    public async Task Dry_run_that_reads_the_dates_gives_the_names_of_the_run(string fallback)
    {
        using var dir = new TempDirectory();
        await FilesAsync(dir);
        PipelineGraph graph = Graph(dir, new { pattern = "{taken:yyyy/MM}/{taken:yyyy-MM-dd}_{name}{ext}", dateTakenFallback = fallback });

        ExecutionResult dry = await DryAsync(dir, graph, readDates: true);
        ExecutionResult live = await LiveAsync(dir, graph);

        dry.Jobs.Select(End).Should().BeEquivalentTo(live.Jobs.Select(End));
        dry.Jobs.Should().OnlyContain(j => j.PreviewMarker == null);
        dry.Should().BeEquivalentTo(new { WithoutDateTaken = 3, DatesNotRead = false });
        live.Should().BeEquivalentTo(new { WithoutDateTaken = 3, DatesNotRead = false, Failed = fallback is "modified" ? 0 : 3 });
        string[] dated = [Path.Combine("2024", "05", "2024-05-06_a.jpg")];
        string[] undated = [.. new[] { "damaged.jpg", "notes.txt", "undated.jpg" }.Select(name => Path.Combine("2026", "01", "2026-01-05_" + name))];
        Tree(Out(dir)).Should().Equal(fallback is "modified" ? [.. dated, .. undated] : dated);
    }

    [Fact]
    public async Task Photo_without_a_date_says_what_happened()
    {
        using var dir = new TempDirectory();
        await FilesAsync(dir);

        ExecutionResult modified = await DryAsync(dir, Graph(dir, new { pattern = "{taken}_{name}{ext}" }), readDates: true);
        ExecutionResult fail = await LiveAsync(dir, Graph(dir, new { pattern = "{taken}_{name}{ext}", dateTakenFallback = "fail" }, "move"));

        Of(modified, "undated.jpg").NodeLog.Should().Contain("RenamePattern: No date taken; used the file's modified date.");
        Of(modified, "damaged.jpg").NodeLog.Should().Contain("RenamePattern: The date taken could not be read; used the file's modified date.");
        Of(modified, "a.jpg").NodeLog.Should().NotContain(l => l.Contains("modified date", StringComparison.Ordinal));
        Of(fail, "undated.jpg").ErrorMessage.Should().Be("This photo has no date taken.");
        Of(fail, "damaged.jpg").ErrorMessage.Should().Be("The date this photo was taken could not be read.");
        Tree(In(dir)).Should().Equal("damaged.jpg", "notes.txt", "undated.jpg");
    }

    [Fact]
    public async Task Plain_dry_run_opens_nothing_and_leaves_the_name_open()
    {
        using var dir = new TempDirectory();
        await FilesAsync(dir);
        var reads = new CountedReads();
        PipelineGraph graph = Graph(dir, new { pattern = "{taken}_{name}{ext}" });
        ExecutionResult dry;
        using (ContentOpenTrap.Arm(Directory.GetFiles(In(dir))))
        {
            dry = await Runner(dir, reads.Open).RunAsync(graph, dryRun: true);
        }

        reads.Opened.Should().BeEmpty();
        dry.Should().BeEquivalentTo(new { Failed = 0, WithoutDateTaken = 0, DatesNotRead = true });
        dry.Jobs.Should().HaveCount(4).And.OnlyContain(j => j.PreviewMarker == PreviewMarker.Unresolved);
        dry.Jobs.Select(j => j.FileName).Should().OnlyContain(name => name.StartsWith("2026-01-05_", StringComparison.Ordinal));
        (await DryAsync(dir, Graph(dir, new { pattern = "{name}{ext}" }), readDates: false)).DatesNotRead.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Original_is_opened_once_for_every_step_and_branch(bool dryRun)
    {
        using var dir = new TempDirectory();
        await FilesAsync(dir);
        var reads = new CountedReads();
        PipelineGraph graph = Graph(dir, new { pattern = "{taken}_{name}{ext}" });
        NodeDefinition extract = PipelineBuilder.Node("MetadataExtract", new { keys = new[] { "EXIF:DateTaken" } });
        NodeDefinition again = PipelineBuilder.Node("RenamePattern", new { pattern = "{taken:yyyy}_{meta:EXIF:DateTaken}_{name}{ext}" });
        NodeDefinition other = PipelineBuilder.Node("FolderOutput", new { path = Path.Combine(dir.Path, "other") });
        graph.Nodes.Add(extract);
        graph.Nodes.Add(again);
        graph.Nodes.Add(other);
        Connect(graph, graph.Nodes[0], extract);
        Connect(graph, extract, again);
        Connect(graph, again, other);

        ExecutionResult result = await Runner(dir, reads.Open).RunAsync(graph, dryRun, readDates: true, progress: null, CancellationToken.None);

        reads.Opened.Should().BeEquivalentTo(Directory.GetFiles(In(dir)));
        result.WithoutDateTaken.Should().Be(3);
        result.Jobs.Should().Contain(j => string.Equals(j.FileName, "2024_2024_05_06 07_08_09_a.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Date_is_the_one_of_the_original_after_a_step_that_writes_a_new_picture()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(In(dir));
        DatedPhoto.Jpeg(Path.Combine(In(dir), "a.jpg"), Taken, size: 64);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = In(dir) })
            .AddTransform("ImageConvert", new { format = "webp" })
            .AddTransform("RenamePattern", new { pattern = "{taken}{ext}" })
            .AddOutput("FolderOutput", new { path = Out(dir) })
            .Build();

        var reads = new CountedReads();
        await Runner(dir, reads.Open).RunAsync(graph);

        Tree(Out(dir)).Should().Equal("2024-05-06.webp");
        reads.Opened.Should().Equal(Path.Combine(In(dir), "a.jpg"));
    }

    [Theory]
    [InlineData("modified", true)]
    [InlineData("modified", false)]
    [InlineData("fail", false)]
    public async Task File_that_does_not_open_fails_and_is_not_called_undated(string fallback, bool dryRun)
    {
        using var dir = new TempDirectory();
        await FilesAsync(dir);
        PipelineRunner runner = Runner(dir, path => path.EndsWith("a.jpg", StringComparison.Ordinal) ? throw new UnauthorizedAccessException("No way in.") : File.OpenRead(path));

        ExecutionResult result = await runner.RunAsync(Graph(dir, new { pattern = "{taken}_{name}{ext}", dateTakenFallback = fallback }, "move"), dryRun, readDates: true, progress: null, CancellationToken.None);

        Of(result, "a.jpg").Should().BeEquivalentTo(new { Status = FileJobStatus.Failed, ErrorMessage = "No way in." });
        result.WithoutDateTaken.Should().Be(3);
        Tree(In(dir)).Should().Contain("a.jpg");
    }

    [Fact]
    public async Task Unknown_answer_for_photos_without_a_date_is_refused_before_the_run()
    {
        using var dir = new TempDirectory();
        await FilesAsync(dir);

        Func<Task> act = () => LiveAsync(dir, Graph(dir, new { pattern = "{taken}{ext}", dateTakenFallback = "skip" }));

        await act.Should().ThrowAsync<NodeConfigurationException>().WithMessage("*'dateTakenFallback' cannot be 'skip'. It must be 'modified' or 'fail'.");
        Directory.Exists(Out(dir)).Should().BeFalse();
    }

    // The guess is 2026-01-05 and the truth 2024-05-06. What is in the way of the one is not in the way of the other.
    [Theory]
    [InlineData("{taken}{ext}", "2026-01-05.jpg", false, "2024-05-06.jpg")]
    [InlineData("{taken}{ext}", "2024-05-06.jpg", false, null)]
    [InlineData("{taken}{ext}", "2026-01-05.jpg", true, "2024-05-06.jpg")]
    [InlineData("{taken}{ext}", "2024-05-06.jpg", true, "2024-05-06.jpg")]
    [InlineData("{taken:yyyy}/x{ext}", "2026", true, "2024/x.jpg")]
    [InlineData("{taken:yyyy}/x{ext}", "2024", true, null)]
    [InlineData("{taken:'COM'M}{ext}", null, true, null)]
    [InlineData("{taken:'COM'd}/x{ext}", null, true, null)]
    [InlineData("{taken:'COM'H}{ext}", null, true, null)]
    [InlineData("{taken:'COM'yyyy}{ext}", null, true, "COM2024.jpg")]
    public async Task Refusal_under_a_guessed_name_is_none_in_the_dry_run(string pattern, string? inTheWay, bool overwrite, string? saved)
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir);
        Directory.CreateDirectory(Out(dir));
        if (inTheWay is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(Out(dir), inTheWay), "in the way");
        }

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(Graph(dir, new { pattern }, "move", overwrite), dir.StagingRoot, dir.Path);

        forecast.Contradictions().Should().BeEmpty();
        FileJob dry = forecast.Dry.Jobs.Should().ContainSingle().Subject;
        dry.Status.Should().Be(FileJobStatus.Succeeded);
        dry.PreviewMarker.Should().Be(PreviewMarker.Unresolved);
        forecast.Dry.OriginalsUndecided.Should().Be(1);
        forecast.Live.Succeeded.Should().Be(saved is null ? 0 : 1);
        if (saved is not null)
        {
            Tree(Out(dir)).Should().Contain(saved.Replace('/', Path.DirectorySeparatorChar));
        }
    }

    [Theory]
    [InlineData("{taken:'COM'M}{ext}", "COM10.jpg")]
    [InlineData("{taken:'COM'd}/x{ext}", "COM12/x.jpg")]
    public async Task Guessed_name_no_system_allows_may_be_a_good_one_in_the_run(string pattern, string saved)
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir, "2024:10:12 13:14:15");

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(Graph(dir, new { pattern }), dir.StagingRoot, dir.Path);

        forecast.Contradictions().Should().BeEmpty();
        forecast.Dry.Jobs.Should().ContainSingle().Which.CurrentPath.Should().Contain("unknown");
        Tree(Out(dir)).Should().Equal(saved.Replace('/', Path.DirectorySeparatorChar));
    }

    [Fact]
    public async Task Refusal_that_holds_for_every_date_is_one_in_the_dry_run()
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir);
        await File.WriteAllTextAsync(Out(dir), "a file where the output folder has to be");

        ExecutionResult dry = await DryAsync(dir, Graph(dir, new { pattern = "{taken}{ext}" }), readDates: false);

        dry.Failed.Should().Be(1);
    }

    /// <summary>The names a file has in the folder it is read from: one that stays has the guessed name, or the real one.</summary>
    [Theory]
    [InlineData("2026-01-05.jpg", true)]
    [InlineData("2024-05-06.jpg", false)]
    public async Task Name_of_a_file_that_stays_is_no_refusal_while_it_is_a_guess(string stays, bool saved)
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir);
        await File.WriteAllTextAsync(Path.Combine(In(dir), stays), "x");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = In(dir) })
            .AddTransform("Filter", new { conditions = new[] { new { field = "size", @operator = "greaterthan", value = "3" } } })
            .AddTransform("RenamePattern", new { pattern = "{taken}{ext}" })
            .AddOutput("FolderOutput", new { path = In(dir), mode = "move", overwrite = true })
            .Build();

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, dir.Path);

        forecast.Contradictions().Should().BeEmpty();
        forecast.Dry.Failed.Should().Be(0);
        forecast.Live.Failed.Should().Be(saved ? 0 : 1);
    }

    /// <summary>A photo that has the guessed name already seems to stay as it is, until its date is read; and the other way round.</summary>
    [Theory]
    [InlineData("2026-01-05.jpg", true)]
    [InlineData("2024-05-06.jpg", false)]
    public async Task Photo_that_has_its_guessed_name_already_is_not_said_to_stay(string name, bool renamed)
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir);
        File.Move(Path.Combine(In(dir), "a.jpg"), Path.Combine(In(dir), name));
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = In(dir) })
            .AddTransform("RenamePattern", new { pattern = "{taken}{ext}" })
            .AddOutput("FolderOutput", new { path = In(dir), mode = "move" })
            .Build();

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, dir.Path);

        forecast.Contradictions().Should().BeEmpty();
        forecast.Dry.OriginalsUndecided.Should().Be(1);
        forecast.Gone.Should().HaveCount(renamed ? 1 : 0);
        Tree(In(dir)).Should().Equal("2024-05-06.jpg");
    }

    [Fact]
    public async Task Name_of_a_photo_that_only_seems_to_stay_is_free_for_another_file()
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir);
        File.Move(Path.Combine(In(dir), "a.jpg"), Path.Combine(In(dir), "2026-01-05.jpg"));
        await File.WriteAllTextAsync(Path.Combine(In(dir), "b.jpg"), "x");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = In(dir) })
            .AddTransform("Filter", new { conditions = new[] { new { field = "size", @operator = "greaterthan", value = "3" } } })
            .AddTransform("RenamePattern", new { pattern = "{taken}{ext}" })
            .AddOutput("FolderOutput", new { path = In(dir), mode = "move", overwrite = true })
            .Build();
        NodeDefinition small = PipelineBuilder.Node("Filter", new { conditions = new[] { new { field = "size", @operator = "lessthan", value = "3" } } });
        NodeDefinition rename = PipelineBuilder.Node("RenamePattern", new { pattern = "2026-01-05{ext}" });
        graph.Nodes.Add(small);
        graph.Nodes.Add(rename);
        Connect(graph, graph.Nodes[0], small);
        Connect(graph, small, rename);
        Connect(graph, rename, graph.Nodes[3]);

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, dir.Path);

        forecast.Contradictions().Should().BeEmpty();
        forecast.Dry.Failed.Should().Be(0);
        forecast.Live.Failed.Should().Be(0);
        Tree(In(dir)).Should().Equal("2024-05-06.jpg", "2026-01-05.jpg");
    }

    /// <summary>A second output saves where the folder of the first may turn out to be, reached directly or through a link.</summary>
    [Theory]
    [InlineData("below")]
    [InlineData("link")]
    [InlineData("same")]
    public async Task Guessed_folder_leaves_every_later_name_below_the_output_open(string second)
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir);
        string year = Directory.CreateDirectory(Path.Combine(Out(dir), "2024")).FullName;
        string place = second is "same" ? Out(dir) : year;
        if (second is "link")
        {
            place = Path.Combine(dir.Path, "alias");
            await LinkFactory.CreateDirectoryLinkAsync(place, year);
        }

        PipelineGraph graph = Graph(dir, new { pattern = "{taken:yyyy}/{name}{ext}" });
        NodeDefinition rename = PipelineBuilder.Node("RenamePattern", new { pattern = second is "same" ? "2024/{name}{ext}" : "{name}{ext}" });
        NodeDefinition output = PipelineBuilder.Node("FolderOutput", new { path = place });
        graph.Nodes.Add(rename);
        graph.Nodes.Add(output);
        Connect(graph, graph.Nodes[0], rename);
        Connect(graph, rename, output);

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, dir.Path);

        forecast.Contradictions().Should().BeEmpty();
        forecast.Dry.Jobs.Should().HaveCount(2).And.OnlyContain(j => j.PreviewMarker == PreviewMarker.Unresolved);
    }

    /// <summary>A later step may make a folder of the real name where it made none of the guess.</summary>
    [Fact]
    public async Task Folder_made_only_of_the_real_name_leaves_later_names_open()
    {
        using var dir = new TempDirectory();
        await PhotoAsync(dir);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = In(dir) })
            .AddTransform("RenamePattern", new { pattern = "{taken:yyyy}{ext}" })
            .AddTransform("RenameRegex", new { pattern = @"2024\.jpg$", replacement = "2024/a.jpg", scope = "fullpath" })
            .AddOutput("FolderOutput", new { path = Out(dir) })
            .Build();
        NodeDefinition rename = PipelineBuilder.Node("RenamePattern", new { pattern = "2024/{name}{ext}" });
        NodeDefinition output = PipelineBuilder.Node("FolderOutput", new { path = Out(dir) });
        graph.Nodes.Add(rename);
        graph.Nodes.Add(output);
        Connect(graph, graph.Nodes[0], rename);
        Connect(graph, rename, output);

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, dir.Path);

        forecast.Contradictions().Should().BeEmpty();
        forecast.Dry.Jobs.Should().HaveCount(2).And.OnlyContain(j => j.PreviewMarker == PreviewMarker.Unresolved);
        Tree(Out(dir)).Should().Contain(Path.Combine("2024", "a.jpg"));
    }

    private static string In(TempDirectory dir) => Path.Combine(dir.Path, "in");

    private static string Out(TempDirectory dir) => Path.Combine(dir.Path, "out");

    private static string[] Tree(string folder) =>
        [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f)).Order(StringComparer.Ordinal)];

    private static FileJob Of(ExecutionResult result, string name) => result.Jobs.Single(j => string.Equals(Path.GetFileName(j.OriginalPath), name, StringComparison.Ordinal));

    private static (string Original, FileJobStatus Status, string Path, string? Error) End(FileJob job) => (job.OriginalPath, job.Status, job.CurrentPath, job.ErrorMessage);

    private static Task PhotoAsync(TempDirectory dir, string taken = Taken)
    {
        string photo = Path.Combine(Directory.CreateDirectory(In(dir)).FullName, "a.jpg");
        DatedPhoto.Jpeg(photo, taken);
        File.SetLastWriteTime(photo, new DateTime(2026, 1, 5, 12, 0, 0, DateTimeKind.Local));
        return Task.CompletedTask;
    }

    /// <summary>One photo with a date, one without, one whose date is damaged, and a file that is no photo.</summary>
    private static async Task FilesAsync(TempDirectory dir)
    {
        await PhotoAsync(dir);
        DatedPhoto.Jpeg(Path.Combine(In(dir), "undated.jpg"), original: "0000:00:00 00:00:00");
        DatedPhoto.Jpeg(Path.Combine(In(dir), "damaged.jpg"), original: "?????????????????????");
        await File.WriteAllTextAsync(Path.Combine(In(dir), "notes.txt"), "one");
        foreach (string file in Directory.GetFiles(In(dir)))
        {
            File.SetLastWriteTime(file, new DateTime(2026, 1, 5, 12, 0, 0, DateTimeKind.Local));
        }
    }

    private static PipelineGraph Graph(TempDirectory dir, object rename, string mode = "copy", bool overwrite = false) =>
        PipelineBuilder.New()
            .AddSource("FolderInput", new { path = In(dir) })
            .AddTransform("RenamePattern", rename)
            .AddOutput("FolderOutput", new { path = Out(dir), mode, overwrite })
            .Build();

    private static void Connect(PipelineGraph graph, NodeDefinition from, NodeDefinition to) => graph.Connections.Add(new Connection { FromNode = from.Id, ToNode = to.Id });

    private static PipelineRunner Runner(TempDirectory dir, Func<string, Stream> open) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot) { OpenForDates = open };

    private static Task<ExecutionResult> DryAsync(TempDirectory dir, PipelineGraph graph, bool readDates) =>
        Runner(dir, File.OpenRead).RunAsync(graph, dryRun: true, readDates, progress: null, CancellationToken.None);

    private static Task<ExecutionResult> LiveAsync(TempDirectory dir, PipelineGraph graph)
    {
        // Moving never makes the output folder.
        if (graph.Nodes[^1].Config.TryGetValue("mode", out System.Text.Json.JsonElement mode) && mode.GetString() is "move")
        {
            Directory.CreateDirectory(Out(dir));
        }

        return Runner(dir, File.OpenRead).RunAsync(graph);
    }
}
