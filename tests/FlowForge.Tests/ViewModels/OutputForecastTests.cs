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
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Microsoft.Extensions.Logging.Abstractions;

using Directory = System.IO.Directory;

namespace FlowForge.Tests.ViewModels;

[Collection(VisualCollection.Name)]
public sealed class OutputForecastTests
{
    private const string Cleaned = "without the location and camera data stored in the photo";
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
    [InlineData("ImageResize", """{"width":400,"dpi":300}""", "at most 400 px wide, 300 dpi")]
    [InlineData("ImageResize", """{"width":400,"mode":"","dpi":0}""", "at most 400 px wide")]
    [InlineData("ImageResize", """{"width":400,"mode":"min"}""", "at most 400 px wide")]
    [InlineData("ImageResize", """{"width":400,"mode":"exact"}""", "resize mode not available")]
    [InlineData("ImageResize", """{"width":40,"height":40,"mode":5}""", "resize mode not available")]
    [InlineData("ImageResize", """{"width":40,"height":40,"mode":"exact","maintainAspect":false}""", "resize mode not available")]
    [InlineData("ImageResize", """{"width":40,"height":40,"mode":" "}""", "at most 40 px")]
    [InlineData("ImageResize", """{"width":400,"mode":"pad"}""", "resized to 400 px wide")]
    [InlineData("ImageResize", "{}", "size not set")]
    [InlineData("ImageCompress", """{"quality":70,"format":"webp"}""", "quality 70, converted to webp")]
    [InlineData("ImageConvert", """{"format":"webp"}""", "converted to webp")]
    [InlineData("RenamePattern", """{"pattern":"{counter:000}{ext}"}""", "unchanged copies, renamed")]
    [InlineData("Filter", "{}", "unchanged copies, only files that pass the filter")]
    [InlineData("Sort", "{}", "unchanged copies")]
    [InlineData("RenamePattern", """{"pattern":"{taken:yyyy/MM}/{name}{ext}"}""", "unchanged copies, renamed, sorted into folders")]
    [InlineData("RenamePattern", """{"pattern":"{dat}/{name}{ext}"}""", "unchanged copies, renamed")]
    [InlineData("RenameRegex", """{"pattern":"^","replacement":"new/","scope":"fullpath"}""", "unchanged copies, renamed, sorted into folders")]
    [InlineData("MetadataRemove", "{}", Cleaned)]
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
            .Should().Be("IGNITE deletes an original once all its copies are written. Files that are skipped or fail stay.");
    }

    // A filter on one branch only: its files skip that output, and go all the same once the other one has them.
    [Theory]
    [InlineData("move", "move", false, "a.jpg", "b.txt")]
    [InlineData("move", "copy", false, "a.jpg")]
    [InlineData("copy", "move", false, "a.jpg", "b.txt")]
    [InlineData("move", "move", true, "a.jpg")]
    public async Task Moving_is_told_as_the_run_does_it(string filtered, string other, bool oneBranch, params string[] gone)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        dir.CreateFiles(Path.Combine("in", "a.jpg"), Path.Combine("in", "b.txt"));
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input });
        NodeDefinition filter = PipelineBuilder.Node("Filter", new { conditions = new[] { new { field = "extension", @operator = "equals", value = ".jpg" } } });
        NodeDefinition first = PipelineBuilder.Node("FolderOutput", new { path = Directory.CreateDirectory(Path.Combine(dir.Path, "first")).FullName, mode = filtered });
        NodeDefinition second = PipelineBuilder.Node("FolderOutput", new { path = Directory.CreateDirectory(Path.Combine(dir.Path, "second")).FullName, mode = other });
        var graph = new PipelineGraph { Nodes = oneBranch ? [source, filter, first] : [source, filter, first, second] };
        graph.Connections.Add(new Connection { FromNode = source.Id, ToNode = filter.Id });
        graph.Connections.Add(new Connection { FromNode = filter.Id, ToNode = first.Id });
        if (!oneBranch)
        {
            graph.Connections.Add(new Connection { FromNode = source.Id, ToNode = second.Id });
        }

        string told = OutputForecast.FateOfOriginals(graph);
        await new PipelineRunner(Registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph);

        new[] { "a.jpg", "b.txt" }.Where(name => !File.Exists(Path.Combine(input, name))).Should().Equal(gone);
        told.Should().Be(oneBranch
            ? "IGNITE deletes an original once all its copies are written. Files that are skipped or fail stay."
            : "IGNITE deletes an original once all its copies are written, if one of them is moved. It stays when a copy fails or none is written.");
    }

    public static TheoryData<string, bool, string, bool> TwoOutputs()
    {
        var rows = new TheoryData<string, bool, string, bool>();
        foreach ((string first, bool firstCleans) in new[] { ("copy", false), ("copy", true), ("move", false), ("move", true) })
        {
            foreach ((string second, bool secondCleans) in new[] { ("copy", false), ("copy", true), ("move", false), ("move", true) })
            {
                rows.Add(first, firstCleans, second, secondCleans);
            }
        }

        return rows;
    }

    // What the page says of each folder and of the originals, against what the run leaves in every one of them.
    [AvaloniaTheory]
    [MemberData(nameof(TwoOutputs))]
    public async Task Cleaned_and_moved_is_told_as_the_run_does_it(string first, bool firstCleans, string second, bool secondCleans)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTaggedImage(Path.Combine(input, "home.jpg"), 32, 32, latitudeRef: "N");
        File.WriteAllText(Path.Combine(input, "notes.txt"), "no picture, so it cannot be cleaned");
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input });
        var graph = new PipelineGraph { Nodes = [source] };
        foreach ((string name, string mode, bool cleans) in new[] { ("first", first, firstCleans), ("second", second, secondCleans) })
        {
            NodeDefinition output = PipelineBuilder.Node("FolderOutput", new { path = Directory.CreateDirectory(Path.Combine(dir.Path, name)).FullName, mode });
            NodeDefinition from = source;
            if (cleans)
            {
                from = PipelineBuilder.Node("MetadataRemove", new { });
                graph.Nodes.Add(from);
                graph.Connections.Add(new Connection { FromNode = source.Id, ToNode = from.Id });
            }

            graph.Nodes.Add(output);
            graph.Connections.Add(new Connection { FromNode = from.Id, ToNode = output.Id });
        }

        IReadOnlyList<WrittenFolderViewModel> folders = OutputForecast.Of(graph, Registry);
        string originals = OutputForecast.FateOfOriginals(graph);
        await new PipelineRunner(Registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph);

        foreach (WrittenFolderViewModel folder in folders)
        {
            folder.What.Contains(Cleaned, StringComparison.Ordinal).Should().Be(!HoldsLocation(Path.Combine(folder.Path, "home.jpg")), folder.Name);
            File.Exists(Path.Combine(folder.Path, "notes.txt")).Should().Be(folder.What.StartsWith("unchanged", StringComparison.Ordinal), folder.Name);
        }

        int moves = new[] { first, second }.Count(mode => mode is "move");
        originals.Should().Be(moves switch
        {
            0 => Unchanged,
            1 => "IGNITE deletes an original once all its copies are written, if one of them is moved. It stays when a copy fails or none is written.",
            _ => "IGNITE deletes an original once all its copies are written. Files that are skipped or fail stay.",
        });
        File.Exists(Path.Combine(input, "home.jpg")).Should().Be(moves == 0);
        File.Exists(Path.Combine(input, "notes.txt")).Should().Be(moves == 0 || firstCleans || secondCleans, "a file that cannot be cleaned stays");
    }

    // One way past the step is enough to bring the location along.
    [AvaloniaFact]
    public async Task An_output_cleaned_and_uncleaned_photos_reach_promises_nothing()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTaggedImage(Path.Combine(input, "home.jpg"), 32, 32, latitudeRef: "N");
        PipelineGraph graph = PipelineBuilder.New().AddSource("FolderInput", new { path = input })
            .AddTransform("MetadataRemove", new { }).AddOutput("FolderOutput", new { path = dir.OutputPath }).Build();
        graph.Connections.Add(new Connection { FromNode = graph.Nodes[0].Id, ToNode = graph.Nodes[2].Id });

        string told = OutputForecast.Of(graph, Registry).Should().ContainSingle().Which.What;
        await new PipelineRunner(Registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph);

        Directory.GetFiles(dir.OutputPath).Where(HoldsLocation).Should().ContainSingle();
        told.Should().Be("files from several branches");
    }

    // The last step that names files decides about folders, so two of them in a row are held against the disk.
    [AvaloniaTheory]
    [InlineData("RenamePattern", """{"pattern":"{parent}/{name}{ext}"}""", "RenamePattern", """{"pattern":"{counter:00}{ext}"}""")]
    [InlineData("RenamePattern", """{"pattern":"{counter:00}{ext}"}""", "RenamePattern", """{"pattern":"{parent}/{name}{ext}"}""")]
    [InlineData("RenamePattern", """{"pattern":"{parent}/{name}{ext}"}""", "RenameAddAffix", """{"prefix":"x_"}""")]
    [InlineData("RenamePattern", """{"pattern":"{name}{ext}"}""", "RenameAddAffix", """{"prefix":"x_"}""")]
    public async Task Folders_are_told_as_the_run_makes_them(string first, string firstSettings, string second, string secondSettings)
    {
        using var dir = new TempDirectory();
        dir.CreateFiles(Path.Combine("in", "a.txt"));
        PipelineGraph graph = Chain(new { path = dir.OutputPath }, (first, firstSettings), (second, secondSettings));
        graph.Nodes[0].Config["path"] = JsonSerializer.SerializeToElement(Path.Combine(dir.Path, "in"));

        string told = OutputForecast.Of(graph, Registry).Should().ContainSingle().Which.What;
        await new PipelineRunner(Registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph);

        Directory.GetFiles(dir.OutputPath, "*", SearchOption.AllDirectories).Should().ContainSingle();
        told.Should().Be(Directory.GetDirectories(dir.OutputPath).Length > 0 ? "unchanged copies, renamed, sorted into folders" : "unchanged copies, renamed");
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

    // The line about the originals is the promise people act on, so it is held against what the output itself says.
    [Fact]
    public void Every_way_of_writing_is_told_as_the_output_does_it()
    {
        int compared = 0;
        foreach (string typeKey in Registry.GetRegisteredTypeKeys().Where(key => Registry.GetCategoryForTypeKey(key) == NodeCategory.Output))
        {
            foreach (Dictionary<string, JsonElement> settings in EveryChoice(Registry.GetConfigSchema(typeKey)))
            {
                PipelineGraph graph = PipelineBuilder.New().AddSource("FolderInput", new { path = Photos }).AddOutput(typeKey, settings).Build();
                IOutputNode output = Registry.GetOutput(graph.Nodes[1]);

                string told = OutputForecast.FateOfOriginals(graph);

                string setup = $"{typeKey} {JsonSerializer.Serialize(settings)}";
                told.Contains("deletes an original", StringComparison.Ordinal).Should().Be(output.MovesOriginals, setup);
                told.Contains("replaces files", StringComparison.Ordinal).Should().Be(output.ReplacesFilesIn is not null, setup);
                told.Contains(Unchanged, StringComparison.Ordinal).Should().Be(!output.MovesOriginals && output.ReplacesFilesIn is null, setup);
                compared++;
            }
        }

        compared.Should().BeGreaterThan(9, "each way to write and to replace, left out and set");
    }

    // Each list and each yes-or-no setting left out and at each of its values, in every combination; the rest once.
    private static List<Dictionary<string, JsonElement>> EveryChoice(IReadOnlyList<ConfigField> fields)
    {
        List<Dictionary<string, JsonElement>> all = [new(StringComparer.Ordinal)];
        foreach (ConfigField field in fields)
        {
            object?[] values = field.Type switch
            {
                ConfigFieldType.Select => [null, .. field.Options!],
                ConfigFieldType.Bool => [null, true, false],
                ConfigFieldType.FolderPath or ConfigFieldType.FilePath when field.Required => [Export],
                _ => [field.DefaultValue],
            };
            all = all.SelectMany(settings => values.Select(value => value is null
                ? settings
                : new Dictionary<string, JsonElement>(settings, StringComparer.Ordinal) { [field.Key] = JsonSerializer.SerializeToElement(value) })).ToList();
        }

        return all;
    }

    private static bool HoldsLocation(string path) => ImageMetadataReader.ReadMetadata(path).OfType<GpsDirectory>().Any();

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
