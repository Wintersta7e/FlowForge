using System.Globalization;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>One table for every system: what a pattern makes of one file, or the sentence it is refused with.</summary>
public class RenamePatternTableTests
{
    private const string Known = "You can use {name}, {ext}, {counter}, {taken}, {modified}, {parent}, {date} and {meta:KEY}.";
    private const string DateHelp = "Use yyyy for the year, MM for the month and dd for the day.";
    private const string NumberHelp = "Write one 0 for each digit, such as {counter:000}.";
    private const string Unpaired = "The { and } in the pattern do not fit together. Write each name part like {name}.";
    private const string NoTime = "{date} is the day of the run and has no time. Use {modified} or {taken} for a time.";
    private const string Characters = "Windows does not allow < > : \" | ? *.";

    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);

    private readonly ITestOutputHelper _output;

    public RenamePatternTableTests(ITestOutputHelper output) => _output = output;

    // The file is Trips/photo.jpg, last changed on 5 January 2026 at 09:08:07 by the clock on the wall, and the seventh.
    [Theory]
    [InlineData("{name}{ext}", "photo.jpg")]
    [InlineData("{parent}_{counter:000}{ext}", "Trips_007.jpg")]
    [InlineData("{counter}-{counter:D3}{ext}", "7-007.jpg")]
    [InlineData("{modified}_{name}{ext}", "2026-01-05_photo.jpg")]
    [InlineData("{modified:yyyy/MM}/{modified:yyyy-MM-dd_HH-mm-ss}{ext}", "2026/01/2026-01-05_09-08-07.jpg")]
    [InlineData(@"{modified:yyyy\MM}\{name}{ext}", "2026/01/photo.jpg")]
    [InlineData(@"{modified:yyyy\}{name}{ext}", "2026/photo.jpg")]
    [InlineData("{modified:M}{ext}", "1.jpg")]
    [InlineData("{taken}{ext}", "2024-05-06.jpg")]
    [InlineData("{taken:yyyy/MM}/{taken:yyyy-MM-dd_HH-mm-ss}{ext}", "2024/05/2024-05-06_23-58-59.jpg")]
    [InlineData(@"{taken:yyyy\d}{ext}", "2024/6.jpg")]
    [InlineData("{taken:HH:mm}{ext}", "23_58.jpg")]
    [InlineData("{modified:d}.{modified:M}.{modified:y}{ext}", "5.1.26.jpg")]
    [InlineData("{modified:H}-{modified:h}-{modified:s}{modified:t}{ext}", "9-9-7A.jpg")]
    [InlineData("{modified:MMMM dddd}{ext}", "January Monday.jpg")]
    [InlineData("{modified:yyyyMMddTHHmmss}{ext}", "20260105T090807.jpg")]
    [InlineData("{modified:yyyy'Jahr'MM}{ext}", "2026Jahr01.jpg")]
    [InlineData("{modified:HH:mm}{ext}", "09_08.jpg")]
    [InlineData("{modified:yyyy'<|>'MM}{ext}", "2026___01.jpg")]
    [InlineData("{counter:0':'0}{ext}", "0_7.jpg")]
    [InlineData("{meta:K}{ext}", "1_250_s__a_b_c_d_e_f_.jpg")]
    [InlineData("{meta:EXIF:Odd/Key}{ext}", "odd.jpg")]
    [InlineData("{meta:Missing}_{name}{ext}", "_photo.jpg")]
    [InlineData("{name} - kopie (ä).x{ext}", "photo - kopie (ä).x.jpg")]
    public async Task Name_a_pattern_makes(string pattern, string expected)
    {
        using var dir = new TempDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(dir.Path, "Trips")).FullName;
        string file = Path.Combine(folder, "photo.jpg");
        DatedPhoto.Jpeg(file, original: "2024:05:06 23:58:59+02:00");
        File.SetLastWriteTime(file, new DateTime(2026, 1, 5, 9, 8, 7, DateTimeKind.Local));

        foreach (RunContext context in new[] { TestRunContext.Live(dir.StagingRoot), new RunContext(dryRun: true, dir.StagingRoot) { ReadDates = true } })
        {
            using RunContext owned = context;
            FileJob job = Job(file);

            await Registry.GetTransform(PipelineBuilder.Node("RenamePattern", new { pattern, startIndex = 7 })).TransformAsync(job, context);

            Path.GetRelativePath(folder, job.CurrentPath).Replace(Path.DirectorySeparatorChar, '/').Should().Be(expected);
        }
    }

    [Theory]
    [InlineData("{dat}_{name}{ext}", "There is no {dat}. " + Known)]
    [InlineData("{Name}{ext}", "There is no {Name}. " + Known)]
    [InlineData("{date yyyy}{ext}", "There is no {date yyyy}. " + Known)]
    [InlineData("{date:}{ext}", "There is no {date:}. " + Known)]
    [InlineData("{meta}{ext}", "There is no {meta}. " + Known)]
    [InlineData("{name:5}{ext}", "There is no {name:5}. " + Known)]
    [InlineData("{name_{counter}{ext}", Unpaired)]
    [InlineData("name}{ext}", Unpaired)]
    [InlineData("{date:YYYY-MM-DD}{ext}", "\"YYYY\" is not part of a date. " + DateHelp)]
    [InlineData("{modified:JJJJ-MM}{ext}", "\"JJJJ\" is not part of a date. " + DateHelp)]
    [InlineData("{date:yyyy-MM-TT}{ext}", "\"TT\" is not part of a date. " + DateHelp)]
    [InlineData("{date:T.M.yyyy}{ext}", "\"T\" is not part of a date. " + DateHelp)]
    [InlineData("{date:yyyy zzz}{ext}", "\"zzz\" is not part of a date. " + DateHelp)]
    [InlineData("{date:yyyy/mm}/{name}{ext}", "\"mm\" means minutes. Use MM for the month.")]
    [InlineData("{date:m}{ext}", "\"m\" means minutes. Use MM for the month.")]
    [InlineData("{taken:YYYY}{ext}", "\"YYYY\" is not part of a date. " + DateHelp)]
    [InlineData("{taken:yyyy-mm}{ext}", "\"mm\" means minutes. Use MM for the month.")]
    [InlineData("{taken:-}{ext}", "\"-\" is not a way to write a date. Write it like yyyy-MM-dd.")]
    [InlineData("{date:HH-mm}{ext}", NoTime)]
    [InlineData("{date:yyyy-MM-dd h}{ext}", NoTime)]
    [InlineData("{date:yyyyMMddTHH}{ext}", NoTime)]
    [InlineData("{date:s}{ext}", NoTime)]
    [InlineData("{date:yyyy'at'fff}{ext}", NoTime)]
    [InlineData("{date:t}{ext}", NoTime)]
    [InlineData("{date:%}{ext}", "\"%\" is not a way to write a date. Write it like yyyy-MM-dd.")]
    [InlineData("{date:yyyy'}{ext}", "\"yyyy'\" is not a way to write a date. Write it like yyyy-MM-dd.")]
    [InlineData("{date:-}{ext}", "\"-\" is not a way to write a date. Write it like yyyy-MM-dd.")]
    [InlineData("{date:ffffffff}{ext}", "\"ffffffff\" is not a way to write a date. Write it like yyyy-MM-dd.")]
    [InlineData("{counter:abc}{ext}", "\"abc\" is not a way to write a number. " + NumberHelp)]
    [InlineData("{counter:Q}{ext}", "\"Q\" is not a way to write a number. " + NumberHelp)]
    [InlineData("{name}:x{ext}", "A name cannot contain \":\". " + Characters)]
    [InlineData("a*{name}{ext}", "A name cannot contain \"*\". " + Characters)]
    [InlineData("\"{name}\"{ext}", "A name cannot contain \"\"\". " + Characters)]
    [InlineData("C:/photos/{name}{ext}", "A name cannot contain \":\". " + Characters)]
    [InlineData("a\t{name}{ext}", "A name cannot contain a tab, a line break or another control character.")]
    public void Sentence_a_pattern_is_refused_with(string pattern, string sentence)
    {
        NodeDefinition step = PipelineBuilder.Node("RenamePattern", new { pattern });

        Registry.Invoking(r => r.GetTransform(step)).Should().Throw<NodeConfigurationException>().Which.Message.Should().Be($"Rename (Pattern): {sentence}");
        PageRefusal.For("RenamePattern", Registry.GetConfigSchema("RenamePattern").Single(f => f.Key is "pattern"), pattern).Should().Be(sentence);
    }

    [Fact]
    public async Task Run_dry_run_canvas_page_and_command_say_the_same_sentence()
    {
        const string sentence = "\"YYYY\" is not part of a date. " + DateHelp;
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "one");
        PipelineGraph graph = Graph(input, Path.Combine(dir.Path, "out"), "{date:YYYY}/{name}{ext}");
        graph.Page = new PipelinePage("Trips", "Files trips.", [new PageQuestion("New name", null, [new PageTarget(graph.Nodes[1].Id, "pattern", null)])]);
        var before = TreeSnapshot.Take(dir.Path);

        foreach (bool dryRun in new[] { true, false })
        {
            await Runner(dir).Invoking(r => r.RunAsync(graph, dryRun)).Should().ThrowAsync<NodeConfigurationException>().WithMessage($"*{sentence}");
        }

        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "tree");
        var editor = new EditorViewModel(NullLogger<EditorViewModel>.Instance, Registry);
        editor.LoadGraph(graph, Registry);
        editor.Nodes[1].ValidationMessage.Should().EndWith(sentence);
        var page = new JobPageViewModel(editor, Registry, new StubDialogService());
        page.InItsWords(editor.SettingRefusals()).Should().Equal($"New name: {sentence}");

        string file = Path.Combine(dir.Path, "trips.ffpipe");
        await PipelineSerializer.SaveAsync(graph, file);
        CliRun command = await CliProcess.RunAsync(["run", file], dir.Path, CancellationToken.None);
        command.ExitCode.Should().NotBe(0);
        command.StdErr.Should().Contain(sentence);
        Directory.Exists(Path.Combine(dir.Path, "out")).Should().BeFalse();
    }

    [Theory]
    [InlineData("RenameAddAffix", "prefix", "12:30 ", "A name cannot contain \":\". Windows does not allow < > : \" | ? *.")]
    [InlineData("RenameAddAffix", "suffix", "?", "A name cannot contain \"?\". Windows does not allow < > : \" | ? *.")]
    [InlineData("RenameRegex", "replacement", "$1|", "A name cannot contain \"|\". Windows does not allow < > : \" | ? *.")]
    public async Task Typed_character_of_the_other_steps_is_refused_with_one_sentence_everywhere(string step, string key, string typed, string sentence)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "one");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform(step, new Dictionary<string, string>(StringComparer.Ordinal) { ["pattern"] = "(a)", [key] = typed })
            .AddOutput("FolderOutput", new { path = Path.Combine(dir.Path, "out") })
            .Build();
        graph.Page = new PipelinePage("Names", "Names files.", [new PageQuestion("New text", null, [new PageTarget(graph.Nodes[1].Id, key, null)])]);
        var before = TreeSnapshot.Take(dir.Path);

        foreach (bool dryRun in new[] { true, false })
        {
            await Runner(dir).Invoking(r => r.RunAsync(graph, dryRun)).Should().ThrowAsync<NodeConfigurationException>().WithMessage($"*): {sentence}");
        }

        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "tree");
        var editor = new EditorViewModel(NullLogger<EditorViewModel>.Instance, Registry);
        editor.LoadGraph(graph, Registry);
        editor.Nodes[1].ValidationMessage.Should().EndWith(sentence);
        var page = new JobPageViewModel(editor, Registry, new StubDialogService());
        page.InItsWords(editor.SettingRefusals()).Should().Equal($"New text: {sentence}");

        string file = Path.Combine(dir.Path, "names.ffpipe");
        await PipelineSerializer.SaveAsync(graph, file);
        CliRun command = await CliProcess.RunAsync(["run", file], dir.Path, CancellationToken.None);
        command.ExitCode.Should().NotBe(0);
        command.StdErr.Should().Contain(sentence);
    }

    // Whichever side of Greenwich the computer is on, one of the two is another day there.
    [Theory]
    [InlineData(0, 30)]
    [InlineData(23, 30)]
    public async Task Modified_is_the_day_on_the_wall(int hour, int minute)
    {
        using var dir = new TempDirectory();
        string file = Path.Combine(dir.Path, "a.txt");
        await File.WriteAllTextAsync(file, "one");
        File.SetLastWriteTime(file, new DateTime(2026, 5, 1, hour, minute, 0, DateTimeKind.Local));
        FileJob job = Job(file);

        await Registry.GetTransform(PipelineBuilder.Node("RenamePattern", new { pattern = "{modified}{ext}" })).TransformAsync(job, TestRunContext.Dry());

        job.FileName.Should().Be("2026-05-01.txt");
    }

    [Fact]
    public async Task Date_is_today_in_the_same_formats()
    {
        FileJob job = Job(Path.Combine(Path.GetTempPath(), "a.txt"));
        DateTime before = DateTime.Today;

        await Registry.GetTransform(PipelineBuilder.Node("RenamePattern", new { pattern = "{date:d}_{date:yyyy'='MM}{date:' this 'M}{ext}" })).TransformAsync(job, TestRunContext.Dry());

        job.FileName.Should().BeOneOf(new[] { before, DateTime.Today }.Select(day => day.ToString("%d'_'yyyy'='MM' this 'M", CultureInfo.InvariantCulture) + ".txt"));
    }

    [Fact]
    public async Task File_that_went_away_has_no_modified_date()
    {
        FileJob job = Job(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.txt"));

        Func<Task> act = () => Registry.GetTransform(PipelineBuilder.Node("RenamePattern", new { pattern = "{modified}{ext}" })).TransformAsync(job, TestRunContext.Live());

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Theory]
    [InlineData("photo.jpg", "{meta:Missing}{ext}", null, "The new name is only an ending, \".jpg\".")]
    [InlineData("photo.jpg", "new/{meta:Missing}.png", null, "The new name is only an ending, \".png\".")]
    [InlineData("photo.jpg", "{meta:Missing} {ext}", null, "The new name is only an ending, \".jpg\".")]
    [InlineData("photo.jpg", "{meta:Missing}", null, "The new name is empty.")]
    [InlineData(".gitignore", "{name}{ext}", ".gitignore", null)]
    [InlineData(".gitignore", "new/{name}{ext}", "new/.gitignore", null)]
    [InlineData(".gitignore", "{name}", null, "The new name is empty.")]
    [InlineData("README", "{name}{ext}", "README", null)]
    public async Task Name_without_its_ending_must_not_be_empty(string original, string pattern, string? expected, string? error)
    {
        using var dir = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        string output = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(input, original), "one");
        PipelineGraph graph = Graph(input, output, pattern, "move");

        ExecutionResult dry = await Runner(dir).RunAsync(graph, dryRun: true);
        FileJob job = (await Runner(dir).RunAsync(graph)).Jobs.Should().ContainSingle().Subject;

        job.ErrorMessage.Should().Be(error);
        File.Exists(Path.Combine(input, original)).Should().Be(error is not null, "a file that fails stays");
        Directory.GetFiles(output, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(output, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Should().Equal(expected is null ? [] : [expected]);
        FileJob preview = dry.Jobs.Should().ContainSingle().Subject;
        if (pattern.Contains("{meta:", StringComparison.Ordinal))
        {
            preview.Status.Should().NotBe(FileJobStatus.Failed, "a dry run does not know what the photo says");
            preview.PreviewMarker.Should().Be(PreviewMarker.Unresolved);
            preview.MayFailAtRun.Should().BeTrue();
            job.NodeLog.Should().Contain("RenamePattern: there is no value for {meta:Missing}; it was left out");
            preview.NodeLog.Should().NotContain(line => line.Contains("no value", StringComparison.Ordinal));
        }
        else
        {
            preview.ErrorMessage.Should().Be(error);
        }
    }

    private static FileJob Job(string file) => new()
    {
        OriginalPath = file,
        CurrentPath = file,
        ContentPath = file,
        Metadata = { ["K"] = "1/250\\s\t\u0001a:b*c?d\"e<f>", ["EXIF:Odd/Key"] = "odd" },
    };

    private static PipelineGraph Graph(string input, string output, string pattern, string mode = "copy") => PipelineBuilder.New()
        .AddSource("FolderInput", new { path = input })
        .AddTransform("RenamePattern", new { pattern })
        .AddOutput("FolderOutput", new { path = output, mode })
        .Build();

    private static PipelineRunner Runner(TempDirectory dir) => new(Registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);
}
