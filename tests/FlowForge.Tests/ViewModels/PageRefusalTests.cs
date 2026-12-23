using System.Text.Json;
using Avalonia.Headless.XUnit;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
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
    private const string DateInName = "The date in the new name cannot be read. Write it like {date:yyyy-MM-dd}.";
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
        { "photo-import-by-date", "New name", "", NewName },
        { "photo-import-by-date", "New name", "{date:%}{ext}", DateInName },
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
        vm.ExecutionLog.ErrorEntries.Should().ContainSingle().Which.Reason.Should().Contain(": ", "the results panel still names the station");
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

    // A page made by hand can ask for any setting of any station.
    [AvaloniaTheory]
    [InlineData("ImageCompress", "quality", "500", "Write a number from 1 to 100.")]
    [InlineData("ImageConvert", "format", "\"gif\"", "Choose one of these: jpg, jpeg, png, webp, bmp, tiff.")]
    [InlineData("RenameAddAffix", "prefix", "\"\"", "Write the text to add to each name.")]
    [InlineData("RenameAddAffix", "suffix", "\"a/b\"", "Leave out slashes and double dots.")]
    [InlineData("RenameRegex", "pattern", "\"(\"", "This text to look for cannot be read. Letters and digits always work; put \\ before any other sign.")]
    [InlineData("MetadataExtract", "keys", "\"\"", "Write an answer here, for example EXIF:DateTaken, File:SizeBytes.")]
    [InlineData("Filter", "conditions", "[{\"field\":\"colour\",\"operator\":\"equals\",\"value\":\"red\"}]", "This answer cannot be used. Write it like [{\"field\":\"extension\",\"operator\":\"equals\",\"value\":\".jpg\"}].")]
    public async Task A_page_that_asks_for_another_setting_stays_plain(string typeKey, string key, string setting, string expected)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = fixture.Temp.Path })
            .AddTransform(typeKey, new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [key] = JsonSerializer.Deserialize<JsonElement>(setting) })
            .AddOutput("FolderOutput", new { path = fixture.Temp.OutputPath })
            .Build();
        graph.Page = new PipelinePage("Mine", "Does things.", [new PageQuestion("Answer", null, [new PageTarget(graph.Nodes[1].Id, key)])]);
        string file = Path.Combine(fixture.Temp.Path, "mine.ffpipe");
        await PipelineSerializer.SaveAsync(graph, file);
        await fixture.ViewModel.OpenRecentCommand.ExecuteAsync(file);

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);

        Question(fixture.ViewModel, "Answer").Problem.Should().Be(expected);
    }

    [Fact]
    public void No_setting_has_technical_words_for_an_answer()
    {
        foreach (string typeKey in Registry.GetRegisteredTypeKeys())
        {
            IReadOnlyList<ConfigField> fields = Registry.GetConfigSchema(typeKey);
            foreach (ConfigField field in fields)
            {
                foreach (bool isEmpty in new[] { true, false })
                {
                    string sentence = PageRefusal.For(typeKey, field, isEmpty);
                    _output.WriteLine($"[page] {typeKey}.{field.Key} empty={isEmpty}: {sentence}");

                    sentence.Should().EndWith(".").And.NotContainAny("pipeline", "station", "node", "'", typeKey, Registry.GetDisplayName(typeKey));
                    string words = field.Placeholder is { } example ? sentence.Replace(example, string.Empty, StringComparison.Ordinal) : sentence;
                    words.Split([' ', '.', ',', ':', ';'], StringSplitOptions.RemoveEmptyEntries)
                        .Should().NotIntersectWith(fields.Select(other => other.Key));
                }
            }
        }

        PageRefusal.For("Unknown", field: null, isEmpty: true).Should().Be("Write an answer here.");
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
        vm.ExecutionLog.Summary.Should().NotContain(Environment.NewLine);
    }

    private static PageQuestionViewModel Question(MainWindowViewModel vm, string label) =>
        vm.JobPage.Questions.Single(question => string.Equals(question.Label, label, StringComparison.Ordinal));
}
