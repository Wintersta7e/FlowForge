using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SixLabors.ImageSharp;
using Xunit.Abstractions;

namespace FlowForge.Tests.Pipeline;

/// <summary>Templates run on real pictures with nothing set but the answers on their page.</summary>
public class TemplatePageRunTests
{
    private const string Versions = "photo-versions";
    private const string HeicRefusal = "HEIC photos cannot be opened; export them as JPEG first";

    private readonly ITestOutputHelper _output;

    public TemplatePageRunTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Every_template_with_a_page_runs_on_the_answers_alone()
    {
        int ran = 0;
        foreach (PipelineTemplate template in PipelineTemplateLibrary.Templates.Where(t => t.Graph.Page is not null))
        {
            using var dir = new TempDirectory();
            (string input, string output) = Folders(dir);
            TestFileFactory.CreatePhoto(Path.Combine(input, "a.jpg"), 120, 80, seed: 1);
            TestFileFactory.CreatePhoto(Path.Combine(input, "b.jpeg"), 80, 120, seed: 2);
            TestFileFactory.CreateTestPng(Path.Combine(input, "c.png"), 90, 60);

            ExecutionResult result = await Runner(dir).RunAsync(Answered(template.Id, input, output));

            _output.WriteLine($"[page-run] {template.Id}: files={result.TotalFiles} delivered={result.Succeeded} failed={result.Failed}");
            result.Failed.Should().Be(0, template.Id);
            int outputs = template.Graph.Nodes.Count(n => string.Equals(n.TypeKey, "FolderOutput", StringComparison.Ordinal));
            result.Succeeded.Should().Be(3 * outputs, "{0} delivers every picture, .jpeg and .png too, to every output", template.Id);
            Directory.GetFiles(output, "*", SearchOption.AllDirectories).Should().HaveCount(3 * outputs, template.Id);
            ran++;
        }

        _output.WriteLine($"[page-run] templates run={ran}");
        ran.Should().Be(4);
    }

    [Fact]
    public async Task Several_versions_writes_three_files_per_photo_and_enlarges_none()
    {
        using var dir = new TempDirectory();
        (string input, string output) = Folders(dir);
        TestFileFactory.CreatePhoto(Path.Combine(input, "wide.jpg"), 3000, 2000, seed: 1);
        TestFileFactory.CreatePhoto(Path.Combine(input, "tall.jpeg"), 1000, 2500, seed: 2);
        TestFileFactory.CreatePhoto(Path.Combine(input, "middle.jpg"), 1200, 800, seed: 3);
        TestFileFactory.CreatePhoto(Path.Combine(input, "small.jpg"), 300, 200, seed: 4);
        TestFileFactory.CreateTestPng(Path.Combine(input, "square.png"), 500, 500);

        ExecutionResult result = await Runner(dir).RunAsync(Answered(Versions, input, output));

        result.Failed.Should().Be(0);
        var written = Directory.GetFiles(output, "*", SearchOption.AllDirectories)
            .Select(file =>
            {
                ImageInfo info = Image.Identify(file);
                return $"{Path.GetRelativePath(output, file).Replace(Path.DirectorySeparatorChar, '/')} {info.Width}x{info.Height}";
            })
            .Order(StringComparer.Ordinal).ToList();
        written.ForEach(_output.WriteLine);
        written.Should().Equal(
            "full/middle.jpg 1200x800",
            "full/small.jpg 300x200",
            "full/square.png 500x500",
            "full/tall.jpeg 1000x2500",
            "full/wide.jpg 3000x2000",
            "thumbs/middle.jpg 400x267",
            "thumbs/small.jpg 300x200",
            "thumbs/square.png 400x400",
            "thumbs/tall.jpeg 160x400",
            "thumbs/wide.jpg 400x267",
            "web/middle.jpg 1200x800",
            "web/small.jpg 300x200",
            "web/square.png 500x500",
            "web/tall.jpeg 819x2048",
            "web/wide.jpg 2048x1365");
        foreach (string name in new[] { "wide.jpg", "tall.jpeg", "middle.jpg", "small.jpg", "square.png" })
        {
            (await File.ReadAllBytesAsync(Path.Combine(output, "full", name)))
                .Should().Equal(await File.ReadAllBytesAsync(Path.Combine(input, name)), "the full size is an unchanged copy");
        }
    }

    // The copies are made; the two sizes that need the picture opened say why there are none, before the run and in it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Several_versions_says_why_a_HEIC_photo_has_no_small_versions(bool withOthers)
    {
        using var dir = new TempDirectory();
        (string input, string output) = Folders(dir);
        await File.WriteAllTextAsync(Path.Combine(input, "IMG_1.heic"), "not opened");
        await File.WriteAllTextAsync(Path.Combine(input, "IMG_2.heif"), "not opened");
        if (withOthers)
        {
            TestFileFactory.CreatePhoto(Path.Combine(input, "a.jpg"), 500, 400, seed: 1);
        }

        foreach (bool dryRun in new[] { true, false })
        {
            ExecutionResult result = await Runner(dir).RunAsync(Answered(Versions, input, output), dryRun);
            var failed = result.Jobs.Where(j => j.Status == FileJobStatus.Failed).ToList();
            _output.WriteLine($"[heic] others={withOthers} dry={dryRun} delivered={result.Succeeded} failed={failed.Count}: {failed.FirstOrDefault()?.ErrorMessage}");

            result.Succeeded.Should().Be(withOthers ? 5 : 2);
            failed.Should().HaveCount(4).And.OnlyContain(j => j.ErrorMessage!.Contains(HeicRefusal, StringComparison.Ordinal));
            failed.Select(j => Path.GetFileName(j.OriginalPath)).Order(StringComparer.Ordinal)
                .Should().Equal("IMG_1.heic", "IMG_1.heic", "IMG_2.heif", "IMG_2.heif");
        }

        Directory.GetFiles(Path.Combine(output, "full")).Should().HaveCount(withOthers ? 3 : 2);
    }

    // The other two image nodes refuse such a photo in the preview too, not only once the run opens it.
    [Theory]
    [InlineData("ImageConvert")]
    [InlineData("ImageCompress")]
    public async Task Every_image_node_refuses_a_HEIC_photo_in_the_preview_as_in_the_run(string typeKey)
    {
        using var dir = new TempDirectory();
        (string input, string output) = Folders(dir);
        await File.WriteAllTextAsync(Path.Combine(input, "IMG_1.HEIC"), "not opened");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("RenamePattern", new { pattern = "{name}.jpg" })
            .AddTransform(typeKey, new { format = "jpg", quality = 80 })
            .AddOutput("FolderOutput", new { path = output })
            .Build();

        foreach (bool dryRun in new[] { true, false })
        {
            ExecutionResult result = await Runner(dir).RunAsync(graph, dryRun);

            result.Jobs.Should().ContainSingle().Which.ErrorMessage.Should().Be($"{typeKey}: {HeicRefusal}.");
        }
    }

    private static (string Input, string Output) Folders(TempDirectory dir)
    {
        string input = Path.Combine(dir.Path, "photos");
        string output = Path.Combine(dir.Path, "export");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        return (input, output);
    }

    // Only From and To are answered; every other question keeps the answer the template ships.
    private static PipelineGraph Answered(string templateId, string input, string output)
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate(templateId);
        PreviewPipelineRows.Answer(graph, "From", input);
        PreviewPipelineRows.Answer(graph, "To", output);
        return graph;
    }

    private static PipelineRunner Runner(TempDirectory dir) => new(
        NodeRegistry.CreateDefault(NullLoggerFactory.Instance),
        NullLogger<PipelineRunner>.Instance,
        stagingRoot: dir.StagingRoot);
}
