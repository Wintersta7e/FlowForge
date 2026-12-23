using System.Text.Json;
using Avalonia.Headless.XUnit;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.ViewModels;

[Collection(VisualCollection.Name)]
public sealed class OutputForecastTests
{
    private const string Unchanged = "Your originals are not changed.";

    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
    private static readonly string Photos = Path.GetFullPath(Path.Combine("forecast", "photos"));
    private static readonly string Export = Path.GetFullPath(Path.Combine("forecast", "export"));

    [AvaloniaFact]
    public void Each_output_of_several_versions_says_what_reaches_it_and_where()
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate("photo-versions");
        PreviewPipelineRows.Answer(graph, "To", Export);

        OutputForecast.Of(graph, Registry).Select(folder => (folder.Name, folder.What, folder.Path)).Should().Equal(
            ("full", "unchanged copies", Path.Combine(Export, "full")),
            ("web", "at most 2048 px, quality 80", Path.Combine(Export, "web")),
            ("thumbs", "at most 400 px", Path.Combine(Export, "thumbs")));
    }

    [AvaloniaFact]
    public void A_missing_answer_shows_no_half_path()
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate("photo-versions");

        OutputForecast.Of(graph, Registry).Select(folder => (folder.Name, folder.Path)).Should().Equal(
            ("full", "no folder chosen yet"), ("web", "no folder chosen yet"), ("thumbs", "no folder chosen yet"));
    }

    [AvaloniaTheory]
    [InlineData("ImageResize", """{"width":1920}""", "at most 1920 px wide")]
    [InlineData("ImageResize", """{"width":800,"height":600}""", "at most 800 × 600 px")]
    [InlineData("ImageResize", """{"width":400,"height":400,"mode":"crop"}""", "cropped to 400 × 400 px")]
    [InlineData("ImageResize", """{"width":400,"height":300,"maintainAspect":false}""", "stretched to 400 × 300 px")]
    [InlineData("ImageResize", "{}", "size not set")]
    [InlineData("ImageCompress", """{"quality":70,"format":"webp"}""", "quality 70, converted to webp")]
    [InlineData("ImageConvert", """{"format":"webp"}""", "converted to webp")]
    [InlineData("RenamePattern", """{"pattern":"{counter:000}{ext}"}""", "unchanged copies, renamed")]
    [InlineData("Filter", "{}", "unchanged copies, only files that pass the filter")]
    [InlineData("Sort", "{}", "unchanged copies")]
    public void A_step_is_told_from_its_settings(string typeKey, string settings, string expected)
    {
        PipelineGraph graph = Chain(new { path = Export }, (typeKey, settings));

        OutputForecast.Of(graph, Registry).Should().ContainSingle().Which.What.Should().Be(expected);
    }

    [AvaloniaFact]
    public void An_output_nothing_leads_to_says_so()
    {
        PipelineGraph graph = Chain(new { path = Export });
        graph.Connections.Clear();

        OutputForecast.Of(graph, Registry).Should().ContainSingle().Which.What.Should().Be("nothing reaches this folder");
    }

    [Fact]
    public void Copies_leave_the_originals_even_beside_them()
    {
        OutputForecast.FateOfOriginals(Chain(new { path = Export, mode = "copy" })).Should().Be(Unchanged);
        OutputForecast.FateOfOriginals(Chain(new { path = Photos, mode = "copy", overwrite = false })).Should().Be(Unchanged);
    }

    [Fact]
    public void Moving_says_the_originals_go()
    {
        OutputForecast.FateOfOriginals(Chain(new { path = Export, mode = "move" }))
            .Should().Be("IGNITE deletes each original once all its copies are written.");
    }

    [Fact]
    public void Replacing_files_where_the_originals_lie_is_said()
    {
        foreach (string folder in new[] { Photos, Photos + Path.DirectorySeparatorChar, Path.Combine(Photos, "sub"), Path.GetDirectoryName(Photos)! })
        {
            OutputForecast.FateOfOriginals(Chain(new { path = folder, overwrite = true }))
                .Should().StartWith("IGNITE can write over your originals:").And.NotContain(Unchanged, "{0} touches the source folder", folder);
        }
    }

    // A link can lead from one folder to the other, and the text of a path does not show it.
    [Fact]
    public void Replacing_files_elsewhere_promises_nothing_it_cannot_see()
    {
        OutputForecast.FateOfOriginals(Chain(new { path = Export, overwrite = true }))
            .Should().Be("export replaces files of the same name. Your originals are changed only if they lie there.");
    }

    private static PipelineGraph Chain(object output, params (string TypeKey, string Settings)[] steps)
    {
        PipelineBuilder builder = PipelineBuilder.New().AddSource("FolderInput", new { path = Photos });
        foreach ((string typeKey, string settings) in steps)
        {
            builder.AddTransform(typeKey, JsonSerializer.Deserialize<JsonElement>(settings));
        }

        return builder.AddOutput("FolderOutput", output).Build();
    }
}
