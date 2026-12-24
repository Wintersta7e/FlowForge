using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.ViewModels;

/// <summary>The words under a box of a job's page are read by someone who has never seen a station or a pipeline file.</summary>
[Collection(VisualCollection.Name)]
public sealed class PageRefusalTests
{
    private const string AnySize = "Write a size in pixels, from 1 to 32768.";
    private const string NewName = "Write the new name, for example {name}_{counter:000}{ext}.";
    private const string DateInName = "\"%\" is not a way to write a date. Write it like yyyy-MM-dd.";
    private const string Names = "Folders and names";
    private const string ReadFrom = "Choose the folder to read from.";
    private const string SaveTo = "Choose the folder to save to.";

    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);

    private readonly ITestOutputHelper _output;

    public PageRefusalTests(ITestOutputHelper output) => _output = output;

    // Every answer the four pages can be given that a run refuses.
    public static TheoryData<string, string, string, string> RefusedAnswers() => new()
    {
        { "photo-versions", "From", "", ReadFrom },
        { "photo-versions", "To", "", SaveTo },
        { "photo-versions", "Web size", "", AnySize },
        { "photo-versions", "Web size", "40000", AnySize },
        { "photo-versions", "Thumbnail size", "", AnySize },
        { "photo-versions", "Thumbnail size", "0", AnySize },
        { "image-web-export", "From", "", ReadFrom },
        { "image-web-export", "To", "", SaveTo },
        { "image-web-export", "Width", "", AnySize },
        { "image-web-export", "Width", "-5", AnySize },
        { "photo-import-by-date", "From", " ", ReadFrom },
        { "photo-import-by-date", "To", " ", SaveTo },
        { "photo-import-by-date", Names, "", NewName },
        { "photo-import-by-date", Names, "{date:%}{ext}", DateInName },
        { "photo-import-by-date", Names, "{dat}{ext}", "There is no {dat}. You can use {name}, {ext}, {counter}, {taken}, {modified}, {parent}, {date} and {meta:KEY}." },
        { "photo-import-by-date", Names, "{name{ext}", "The { and } in the pattern do not fit together. Write each name part like {name}." },
        { "photo-import-by-date", Names, "{taken:YYYY}{ext}", "\"YYYY\" is not part of a date. Use yyyy for the year, MM for the month and dd for the day." },
        { "photo-import-by-date", Names, "{taken:yyyy/mm}/{name}{ext}", "\"mm\" means minutes. Use MM for the month." },
        { "photo-import-by-date", Names, "{date:HH}{ext}", "{date} is the day of the run and has no time. Use {modified} or {taken} for a time." },
        { "photo-import-by-date", Names, "{counter:abc}{ext}", "\"abc\" is not a way to write a number. Write one 0 for each digit, such as {counter:000}." },
        { "photo-import-by-date", Names, "a:{name}{ext}", "A name cannot contain \":\". Windows does not allow < > : \" | ? *." },
        { "photo-import-by-date", Names, "a\t{name}{ext}", "A name cannot contain a tab, a line break or another control character." },
        { "photo-import-by-date", Names, "/{name}{ext}", "The pattern must not start with /. Folders are made inside the output folder." },
        { "photo-import-by-date", Names, "../{name}{ext}", "A folder in the pattern cannot be named \"..\". Folders are made inside the output folder." },
        { "photo-import-by-date", Names, "{parent}//{name}{ext}", "A folder in the pattern has no name. Remove the extra / or write a name between them." },
        { "photo-import-by-date", "Photos without a date taken", "guess", "\"guess\" is not available. Choose one of these: modified, fail." },
        { "batch-sequential-rename", "From", "", ReadFrom },
        { "batch-sequential-rename", "To", "", SaveTo },
        { "batch-sequential-rename", "New name", "", NewName },
        { "batch-sequential-rename", "New name", "{date:%}{ext}", DateInName },
    };

    [AvaloniaTheory]
    [MemberData(nameof(RefusedAnswers))]
    public async Task A_refused_answer_reads_as_one_plain_sentence(string template, string label, string answer, string expected)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        await vm.LoadTemplateCommand.ExecuteAsync(template);
        Question(vm, "From").Text = fixture.Temp.Path;
        Question(vm, "To").Text = fixture.Temp.OutputPath;
        PageQuestionViewModel question = Question(vm, label);
        question.Text = answer;

        await vm.DryRunCommand.ExecuteAsync(null);

        question.Problem.Should().Be(expected);
        vm.JobPage.Questions.Where(other => other != question).Should().OnlyContain(other => !other.HasProblem);
        vm.ExecutionLog.ErrorEntries.Should().ContainSingle().Which.Reason.Should().Be($"{label}: {expected}");
    }

    [Fact]
    public void Every_question_of_every_page_is_covered()
    {
        string[] asked = PipelineTemplateLibrary.Templates
            .SelectMany(template => (PipelineTemplateLibrary.CreateFromTemplate(template.Id).Page?.Questions ?? []).Select(question => $"{template.Id}/{question.Label}"))
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] covered = RefusedAnswers().Select(row => $"{row[0]}/{row[1]}").Distinct(StringComparer.Ordinal)
            .Append("batch-sequential-rename/First number") // any whole number will do, and an empty box means 1
            .Order(StringComparer.Ordinal)
            .ToArray();

        covered.Should().Equal(asked);
    }

    // Patterns put together from pieces, so that a refusal added to the station later is asked for its words here too.
    [Fact]
    public void Every_refusal_of_a_pattern_has_its_own_sentence_on_the_page()
    {
        string[] pieces =
        [
            string.Empty, "{name}", "{ext}", "{dat}", "{", "}", "{date:%}", "{taken:YYYY}", "{taken:mm}", "{date:HH}", "{date:yyyy/}", "{counter:abc}",
            "a", ":", "\t", "/", "\\", ".", "..", " ",
        ];
        ConfigField field = Registry.GetConfigSchema("RenamePattern").Single(f => string.Equals(f.Key, "pattern", StringComparison.Ordinal));
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string pattern in from a in pieces from b in pieces from c in pieces select a + b + c)
        {
            if (!string.IsNullOrWhiteSpace(pattern) && RenamePatternNode.WhyRefused(pattern) is { } reason)
            {
                PageRefusal.For("RenamePattern", field, pattern).Should().Be(reason);
                found.Add(Kind(reason));
            }
        }

        _output.WriteLine($"[page] pattern refusals={found.Count}{string.Concat(found.Select(kind => $"\n  {kind}"))}");
        string[] onPage = [.. RefusedAnswers().Where(row => Names.Equals(row[1]) && !NewName.Equals(row[3])).Select(row => Kind((string)row[3]))];
        onPage.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(found);

        // Without what it quotes from the answer.
        static string Kind(string sentence) => Regex.Replace(sentence, "^There is no .*?}\\.|\"[^\"]*\"", "#", RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    [AvaloniaFact]
    public async Task Results_that_would_be_read_again_ask_for_another_folder_and_nothing_else()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        await vm.LoadTemplateCommand.ExecuteAsync("photo-import-by-date");
        Question(vm, "From").Text = fixture.Temp.Path;
        Question(vm, "To").Text = fixture.Temp.Path;

        await vm.DryRunCommand.ExecuteAsync(null);

        const string onPage = "The results go into the input folder, and the new names make folders there. The next run would pick up its own results. Choose another output folder.";
        Question(vm, "To").Problem.Should().Be(onPage);
        vm.ExecutionLog.ErrorEntries.Should().ContainSingle().Which.Reason.Should().Be($"To: {onPage}");
        vm.IsPageOpen.Should().BeTrue();
        vm.Editor.Nodes.Single(node => node.TypeKey is "FolderOutput").ValidationMessage.Should().EndWith("or turn off \"Include Subfolders\".", "the canvas shows that setting");
    }

    // A page made by hand can ask for any setting of any station.
    [AvaloniaTheory]
    [InlineData("ImageCompress", "quality", "500", "Write a number from 1 to 100.")]
    [InlineData("ImageConvert", "format", "\"bmp\"", "\"bmp\" is not available. Choose one of these: jpg, jpeg, png, webp, tiff.")]
    [InlineData("ImageConvert", "format", "\"\"", "Choose one of these: jpg, jpeg, png, webp, tiff.")]
    [InlineData("ImageCompress", "format", "\"tiff\"", "\"tiff\" is not available. Choose one of these: jpg, jpeg, png, webp.")]
    [InlineData("ImageResize", "mode", "\"exact\"", "\"exact\" is not available. Choose one of these: max, min, crop, pad, stretch.")]
    [InlineData("ImageResize", "dpi", "70000", "Write a whole number from 0 to 65535. With 0, each picture keeps its own.")]
    [InlineData("RenameAddAffix", "prefix", "\"\"", "Write the text to add to each name.")]
    [InlineData("RenameAddAffix", "suffix", "\"a/b\"", "Leave out slashes and double dots.")]
    [InlineData("RenameAddAffix", "suffix", "\"a:b\"", "A name cannot contain \":\". Windows does not allow < > : \" | ? *.")]
    [InlineData("RenameRegex", "pattern", "\"(\"", "This text to look for cannot be read. Letters and digits always work; put \\ before any other sign.")]
    [InlineData("MetadataExtract", "keys", "\"\"", "Write an answer here, for example EXIF:DateTaken, File:SizeBytes.")]
    [InlineData("Filter", "conditions", "[{\"field\":\"colour\",\"operator\":\"equals\",\"value\":\"red\"}]", "This answer cannot be used. Write it like [{\"field\":\"extension\",\"operator\":\"equals\",\"value\":\".jpg\"}].")]
    public async Task A_page_that_asks_for_another_setting_stays_plain(string typeKey, string key, string setting, string expected)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = fixture.Temp.Path })
            .AddTransform(typeKey, With(typeKey, key, JsonSerializer.Deserialize<JsonElement>(setting)))
            .AddOutput("FolderOutput", new { path = fixture.Temp.OutputPath })
            .Build();
        graph.Page = new PipelinePage("Mine", "Does things.", [new PageQuestion("Answer", null, [new PageTarget(graph.Nodes[1].Id, key)])]);
        string file = Path.Combine(fixture.Temp.Path, "mine.ffpipe");
        await PipelineSerializer.SaveAsync(graph, file);
        await fixture.ViewModel.OpenRecentCommand.ExecuteAsync(file);

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);

        Question(fixture.ViewModel, "Answer").Problem.Should().Be(expected);
        fixture.ViewModel.ExecutionLog.ErrorEntries.Should().Contain(entry => entry.Reason == $"Answer: {expected}");
        JsonElement asWritten = JsonSerializer.Deserialize<JsonElement>(setting);
        JsonElement.DeepEquals(fixture.ViewModel.Editor.Nodes[1].Config[key], asWritten).Should().BeTrue("a refused value is shown, never replaced");
        JsonElement.DeepEquals((await PipelineSerializer.LoadAsync(file)).Nodes[1].Config[key], asWritten).Should().BeTrue("the file is not touched");
    }

    [Fact]
    public void No_setting_has_technical_words_for_an_answer()
    {
        foreach (string typeKey in Registry.GetRegisteredTypeKeys())
        {
            IReadOnlyList<ConfigField> fields = Registry.GetConfigSchema(typeKey);
            foreach (ConfigField field in fields)
            {
                foreach (string answer in new[] { string.Empty, "something" })
                {
                    string sentence = PageRefusal.For(typeKey, field, answer);
                    _output.WriteLine($"[page] {typeKey}.{field.Key} answer=\"{answer}\": {sentence}");

                    sentence.Should().EndWith(".").And.NotContainAny("pipeline", "station", "node", "'", typeKey, Registry.GetDisplayName(typeKey));
                    string words = field.Placeholder is { } example ? sentence.Replace(example, string.Empty, StringComparison.Ordinal) : sentence;
                    words.Split([' ', '.', ',', ':', ';'], StringSplitOptions.RemoveEmptyEntries)
                        .Should().NotIntersectWith(fields.Select(other => other.Key));
                }
            }
        }

        PageRefusal.For("Unknown", field: null, answer: null).Should().Be("Write an answer here.");
    }

    [AvaloniaFact]
    public async Task One_missing_folder_is_one_failure()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        await vm.LoadTemplateCommand.ExecuteAsync("photo-versions");
        Question(vm, "From").Text = fixture.Temp.Path;

        await vm.RunCommand.ExecuteAsync(null);

        vm.ExecutionLog.ErrorCount.Should().Be(1, "three outputs wait for one answer");
        vm.ExecutionLog.ErrorEntries.Should().ContainSingle();
        vm.ExecutionLog.Summary.Should().Be($"Execution failed: To: {SaveTo}");
    }

    // The settings the station refuses first are set, so that only the asked one is left to refuse.
    private static Dictionary<string, JsonElement> With(string typeKey, string key, JsonElement setting)
    {
        var config = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (typeKey is "ImageResize")
        {
            config["width"] = JsonSerializer.SerializeToElement(50);
        }

        if (typeKey is "ImageCompress")
        {
            config["quality"] = JsonSerializer.SerializeToElement(80);
        }

        config[key] = setting;
        return config;
    }

    private static PageQuestionViewModel Question(MainWindowViewModel vm, string label) =>
        vm.JobPage.Questions.Single(question => string.Equals(question.Label, label, StringComparison.Ordinal));
}
