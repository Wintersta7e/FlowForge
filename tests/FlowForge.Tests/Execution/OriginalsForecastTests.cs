using System.Globalization;
using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>What a dry run says about originals, checked against the originals the real run after it deletes.</summary>
public class OriginalsForecastTests
{
    private const string Delete = OriginalsForecast.Delete;
    private const string Keep = OriginalsForecast.Keep;
    private const string Undecided = OriginalsForecast.Undecided;
    private const string Replace = OriginalsForecast.Replace;
    private const string MayBeReplaced = OriginalsForecast.MayBeReplaced;

    private readonly ITestOutputHelper _output;

    public OriginalsForecastTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Original_goes_once_every_copy_is_in_place()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", "a"), ("b.txt", "b"));
        await SayAsync(dir, Fan(source, Output(dir, "moved", "move"), Output(dir, "copied", "copy")), ("a.txt", Delete), ("b.txt", Delete));
    }

    [Fact]
    public async Task Copy_pipeline_says_nothing_about_originals()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", "a"));
        await SayAsync(dir, Fan(source, Output(dir, "copied", "copy")));
    }

    [Fact]
    public async Task Original_with_a_failing_branch_is_kept()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", "a"), ("b.txt", "b"));
        await WriteAsync(dir, "copied", ("a.txt", "a longer text"));
        await SayAsync(dir, Fan(source, Output(dir, "moved", "move"), Output(dir, "copied", "copy")), ("a.txt", Keep), ("b.txt", Delete));
    }

    [Fact]
    public async Task Missing_move_folder_keeps_every_original()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", "a"));
        NodeDefinition output = Output(dir, "moved", "move");
        Directory.Delete(Path.Combine(dir.Path, "moved"));
        await SayAsync(dir, Fan(source, output), ("a.txt", Keep));
    }

    [Fact]
    public async Task Original_a_filter_drops_is_kept()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", "a"), ("b.log", "b"));
        await SayAsync(dir, Chain(source, Filter("extension", "equals", ".txt"), Output(dir, "moved", "move")), ("a.txt", Delete), ("b.log", Keep));
    }

    /// <summary>Same size: the bytes decide. Without overwrite both answers keep the original, so the dry run knows.</summary>
    [Theory]
    [InlineData(true, Undecided)]
    [InlineData(false, Keep)]
    public async Task File_of_the_same_size_at_the_destination(bool overwrite, string expected)
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("same.txt", "one"), ("differs.txt", "two"), ("new.txt", "new"));
        await WriteAsync(dir, "moved", ("same.txt", "one"), ("differs.txt", "xxx"));
        OriginalsForecast forecast = await SayAsync(
            dir,
            Fan(source, Output(dir, "moved", "move", overwrite)),
            ("same.txt", expected),
            ("differs.txt", expected),
            ("new.txt", Delete));
        forecast.Gone.Should().HaveCount(overwrite ? 2 : 1, "only the file that differs is replaced, and only with overwrite on");
    }

    /// <summary>The backup name is taken by another file of the run, so the existing file is never replaced.</summary>
    [Fact]
    public async Task Taken_backup_name_keeps_the_original()
    {
        using var dir = new TempDirectory();
        NodeDefinition first = await SourceAsync(dir, "first", ("x.txt.bak", "took the name"));
        NodeDefinition second = await SourceAsync(dir, "second", ("x.txt", "one"));
        await WriteAsync(dir, "moved", ("x.txt", "two"));
        NodeDefinition output = Output(dir, "moved", "move", overwrite: true, backup: true);
        PipelineGraph graph = Graph([first, second, output], (first, output), (second, output));
        await SayAsync(dir, graph, ("x.txt.bak", Delete), ("x.txt", Keep));
    }

    [Fact]
    public async Task Picture_that_may_not_open_leaves_its_original_undecided()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("broken.png", "not a picture"), ("notes.txt", "no picture either"));
        TestFileFactory.CreateTestPng(Path.Combine(dir.Path, "in", "good.png"));
        OriginalsForecast forecast = await SayAsync(
            dir,
            Chain(source, Resize(), Output(dir, "moved", "move")),
            ("broken.png", Undecided),
            ("good.png", Undecided),
            ("notes.txt", Keep));
        forecast.Gone.Select(g => Path.GetFileName(g)).Should().Equal("good.png");
    }

    [Theory]
    [InlineData(false, Keep)]
    [InlineData(true, MayBeReplaced)]
    public async Task Original_saved_onto_itself(bool resized, string expected)
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", []);
        TestFileFactory.CreateTestPng(Path.Combine(dir.Path, "in", "a.png"));
        NodeDefinition output = Output(dir, "in", "move", overwrite: true);
        await SayAsync(dir, resized ? Chain(source, Resize(), output) : Fan(source, output), ("a.png", expected));
    }

    [Fact]
    public async Task Original_another_result_replaces_is_said_to_be_replaced()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", "from a"), ("b.txt", "b"));
        NodeDefinition rename = PipelineBuilder.Node("RenameRegex", new { pattern = "^a", replacement = "b" });
        await SayAsync(dir, Chain(source, rename, Output(dir, "in", "move", overwrite: true)), ("a.txt", Delete), ("b.txt", Replace));
    }

    /// <summary>A filter drops b.txt long before anything is known of the file that would take its place.</summary>
    [Theory]
    [InlineData("from a", false)]
    [InlineData("from a", true)]
    [InlineData("b", false)]
    public async Task Dropped_original_is_said_to_be_kept_and_so_is_the_one_that_wants_its_name(string content, bool backup)
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", content), ("b.txt", "B"));
        NodeDefinition rename = PipelineBuilder.Node("RenameRegex", new { pattern = "^a", replacement = "b" });
        NodeDefinition output = Output(dir, "in", "move", overwrite: true, backup);
        OriginalsForecast forecast = await SayAsync(dir, Chain(source, Filter("filename", "equals", "a.txt"), rename, output), ("a.txt", Keep), ("b.txt", Keep));
        forecast.Changed.Should().BeEmpty();
    }

    /// <summary>b.txt is refused at its copy before the other output's file is known to want its place.</summary>
    [Fact]
    public async Task Original_with_a_failing_result_is_said_to_be_kept_from_other_results()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("b.txt", "b"));
        NodeDefinition other = await SourceAsync(dir, "other", ("b.txt", "from the other folder"));
        await WriteAsync(dir, "moved", ("b.txt", "a longer text"));
        NodeDefinition moving = Output(dir, "moved", "move");
        NodeDefinition replacing = Output(dir, "in", "copy", overwrite: true);
        await SayAsync(dir, Graph([source, other, moving, replacing], (source, moving), (other, replacing)), ("b.txt", Keep));
    }

    /// <summary>The size filter may let the resized picture pass after all, but it then finds a file that stays.</summary>
    [Fact]
    public async Task Dropped_original_is_said_to_be_kept_from_a_picture_the_dry_run_missed()
    {
        using var dir = new TempDirectory();
        NodeDefinition pictures = await SourceAsync(dir, "pictures", []);
        TestFileFactory.CreateTestPng(Path.Combine(dir.Path, "pictures", "b.png"), 900, 900);
        NodeDefinition source = await SourceAsync(dir, "in", ("b.png", "b"));
        NodeDefinition smaller = Filter("size", "lessthan", "500");
        NodeDefinition none = Filter("extension", "equals", ".none");
        NodeDefinition replacing = Output(dir, "in", "copy", overwrite: true);
        NodeDefinition moving = Output(dir, "moved", "move");
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        PipelineGraph graph = Graph(
            [pictures, source, resize, smaller, none, replacing, moving],
            (pictures, resize), (resize, smaller), (smaller, replacing), (source, none), (none, moving));
        OriginalsForecast forecast = await SayAsync(dir, graph, ("b.png", Keep));
        forecast.Changed.Should().BeEmpty();
    }

    /// <summary>
    /// x.bak may hold what the first job brings. If so, the second one's backup has no name, x is not replaced and the
    /// third job moves it.
    /// </summary>
    [Theory]
    [InlineData("same")]
    [InlineData("else")]
    public async Task Backup_name_a_comparison_may_take_leaves_the_original_open(string there)
    {
        using var dir = new TempDirectory();
        NodeDefinition first = await SourceAsync(dir, "first", ("x.bak", "same"));
        NodeDefinition second = await SourceAsync(dir, "second", ("x", "longer than the original"));
        NodeDefinition third = await SourceAsync(dir, "in", ("x", "original"));
        await WriteAsync(dir, "in", ("x.bak", there));
        third.Config["filter"] = JsonSerializer.SerializeToElement("x");
        NodeDefinition copying = Output(dir, "in", "copy");
        NodeDefinition replacing = Output(dir, "in", "copy", overwrite: true, backup: true);
        NodeDefinition moving = Output(dir, "moved", "move");
        PipelineGraph graph = Graph([first, second, third, copying, replacing, moving], (first, copying), (second, replacing), (third, moving));
        OriginalsForecast forecast = await SayAsync(dir, graph, ("x", OriginalsForecast.Anything));
        forecast.Gone.Should().HaveCount(string.Equals(there, "same", StringComparison.Ordinal) ? 1 : 0);
    }

    [Theory]
    [InlineData("sub", true, "move")]
    [InlineData("sub", true, "copy")]
    [InlineData("sub/deep", true, "move")]
    [InlineData("sub", false, "copy")]
    public async Task File_where_a_folder_has_to_be_keeps_the_original(string folder, bool belowOutput, string mode)
    {
        using var dir = new TempDirectory();
        string subfolder = Path.Combine([.. folder.Split('/')]);
        await WriteAsync(dir, Path.Combine("in", subfolder), ("x.txt", "x"));
        await WriteAsync(dir, "in", ("y.txt", "y"));
        await WriteAsync(dir, "out", ("sub", "a plain file"));
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = Path.Combine(dir.Path, "in"), recursive = true });
        string path = Path.Combine(dir.Path, belowOutput ? "out" : Path.Combine("out", "sub", "below"));
        NodeDefinition output = PipelineBuilder.Node("FolderOutput", new { path, mode, preserveStructure = true, sourceBasePath = Path.Combine(dir.Path, "in") });
        NodeDefinition moving = Output(dir, "moved", "move");
        OriginalsForecast forecast = await SayAsync(dir, Fan(source, output, moving), ("x.txt", Keep), ("y.txt", belowOutput ? Delete : Keep));
        foreach (ExecutionResult result in new[] { forecast.Dry, forecast.Live })
        {
            result.Jobs.Where(j => j.Status == FileJobStatus.Failed).Select(j => j.ErrorMessage).Should().HaveCount(belowOutput ? 1 : 2)
                .And.OnlyContain(message => message!.Contains("is a file, so no folder can be", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// One file is saved as <c>sub</c> and another needs a folder of that name. Whichever claims first has it: the file
    /// that needs the folder is refused, and the file that wants the name gets the next number.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Name_one_file_takes_and_another_needs_as_a_folder_goes_to_the_first(bool fileFirst)
    {
        using var dir = new TempDirectory();
        NodeDefinition files = await SourceAsync(dir, "files", ("sub", "a plain file"));
        await WriteAsync(dir, Path.Combine("tree", "sub"), ("x.txt", "x"));
        string tree = Path.Combine(dir.Path, "tree");
        NodeDefinition nested = PipelineBuilder.Node("FolderInput", new { path = tree, recursive = true });
        NodeDefinition flat = Output(dir, "out", "move");
        string output = Path.Combine(dir.Path, "out");
        NodeDefinition structured = PipelineBuilder.Node("FolderOutput", new { path = output, mode = "move", preserveStructure = true, sourceBasePath = tree });
        PipelineGraph graph = fileFirst
            ? Graph([files, nested, flat, structured], (files, flat), (nested, structured))
            : Graph([files, nested, flat, structured], (nested, structured), (files, flat));

        OriginalsForecast forecast = await SayAsync(dir, graph, ("sub", Delete), ("x.txt", fileFirst ? Keep : Delete));

        foreach (ExecutionResult result in new[] { forecast.Dry, forecast.Live })
        {
            string?[] refusals = [.. result.Jobs.Where(j => j.Status == FileJobStatus.Failed).Select(j => j.ErrorMessage)];
            refusals.Should().HaveCount(fileFirst ? 1 : 0, "a folder made first is no obstacle to a file, which gets a number");
            refusals.Where(message => !message!.Contains("is a file this run saves, so no folder can be made there", StringComparison.Ordinal)).Should().BeEmpty();
        }

        Directory.GetFiles(output, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(output, path))
            .Should().BeEquivalentTo(fileFirst ? ["sub"] : new[] { "sub_1", Path.Combine("sub", "x.txt") });
    }

    [Fact]
    public async Task Original_two_paths_lead_to_is_named_once()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.txt", "a"));
        string alias = Path.Combine(dir.Path, "alias");
        await LinkFactory.CreateDirectoryLinkAsync(alias, Path.Combine(dir.Path, "in"));
        NodeDefinition linked = PipelineBuilder.Node("FolderInput", new { path = alias });
        NodeDefinition output = Output(dir, "moved", "move");
        PipelineGraph graph = Graph([source, linked, output], (source, output), (linked, output));
        OriginalsForecast forecast = await SayAsync(dir, graph, trap: false, ("a.txt", Delete));
        forecast.Live.Succeeded.Should().Be(2);
    }

    /// <summary>The picture's name is in its tags, so it may turn out to be the name of any original in the folder.</summary>
    [Fact]
    public async Task Unknown_name_leaves_every_original_in_its_folder_undecided()
    {
        using var dir = new TempDirectory();
        NodeDefinition pictures = await SourceAsync(dir, "pictures", []);
        TestFileFactory.CreateTestPng(Path.Combine(dir.Path, "pictures", "b.txt"));
        NodeDefinition texts = await SourceAsync(dir, "in", ("b.txt", "b"));
        NodeDefinition rename = PipelineBuilder.Node("RenamePattern", new { pattern = "{meta:EXIF:CameraModel}{name}{ext}" });
        NodeDefinition intoTexts = Output(dir, "in", "copy", overwrite: true);
        NodeDefinition moved = Output(dir, "moved", "move");
        PipelineGraph graph = Graph([pictures, texts, rename, intoTexts, moved], (pictures, rename), (rename, intoTexts), (texts, moved));
        OriginalsForecast forecast = await SayAsync(dir, graph, ("b.txt", OriginalsForecast.Anything));
        forecast.Gone.Should().BeEmpty("the picture was saved under its name");
    }

    /// <summary>
    /// The broken picture claims x.png first in the preview; the real run refuses it, and the other x.png then meets the
    /// file it may not replace.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Name_a_refused_picture_gives_up_leaves_the_next_original_undecided(bool onlyReadsTags)
    {
        using var dir = new TempDirectory();
        NodeDefinition pictures = await SourceAsync(dir, "pictures", []);
        await File.WriteAllBytesAsync(Path.Combine(dir.Path, "pictures", "x.png"), Convert.FromHexString("FFD8010203"));
        NodeDefinition others = await SourceAsync(dir, "others", ("x.png", "straight through"));
        await WriteAsync(dir, "moved", ("x.png", "already here, and longer than the other two"));
        NodeDefinition open = onlyReadsTags ? PipelineBuilder.Node("MetadataExtract", new { keys = new[] { "EXIF:ISO" } }) : Resize();
        NodeDefinition copying = Output(dir, "copied", "copy");
        NodeDefinition replacing = Output(dir, "moved", "copy", overwrite: true);
        NodeDefinition moving = Output(dir, "moved", "move");
        PipelineGraph graph = Graph([pictures, others, open, copying, replacing, moving], (pictures, open), (open, copying), (open, replacing), (others, moving));
        OriginalsForecast forecast = await SayAsync(dir, graph, ("x.png", Undecided));
        forecast.Gone.Should().BeEmpty("the name went back to the file that differs");
    }

    /// <summary>A file that is refused, or that a filter lets through after all, shifts the numbers after it.</summary>
    [Theory]
    [InlineData(false, "1.txt")]
    [InlineData(true, "2.txt")]
    public async Task Number_that_depends_on_an_earlier_picture_leaves_the_original_undecided(bool filteredBySize, string taken)
    {
        using var dir = new TempDirectory();
        NodeDefinition pictures = await SourceAsync(dir, "pictures", []);
        string picture = Path.Combine(dir.Path, "pictures", "p.png");
        if (filteredBySize)
        {
            TestFileFactory.CreateTestPng(picture, 900, 900);
        }
        else
        {
            await File.WriteAllTextAsync(picture, "not a picture");
        }

        NodeDefinition texts = await SourceAsync(dir, "texts", ("t.txt", "t"));
        await WriteAsync(dir, "moved", (taken, "already here"));
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition filter = Filter("size", "lessthan", "500");
        NodeDefinition number = PipelineBuilder.Node("RenamePattern", new { pattern = "{counter}{ext}" });
        NodeDefinition moving = Output(dir, "moved", "move");
        PipelineGraph graph = filteredBySize
            ? Graph([pictures, texts, resize, filter, number, moving], (pictures, resize), (resize, filter), (filter, number), (texts, number), (number, moving))
            : Graph([pictures, texts, resize, number, moving], (pictures, resize), (resize, number), (texts, number), (number, moving));
        OriginalsForecast forecast = await SayAsync(dir, graph, ("p.png", Undecided), ("t.txt", Undecided));
        forecast.Gone.Should().NotContain(g => g.EndsWith("t.txt", StringComparison.Ordinal), "its number led to a file that is already there");
    }

    /// <summary>The metadata step opens the file in the real run only, and fails on some damaged ones.</summary>
    [Theory]
    [InlineData("", null)]
    [InlineData("49", null)]
    [InlineData("49492A00080000", null)]
    [InlineData("FFD8010203", false)]
    public async Task Tags_that_may_not_be_readable_leave_the_original_undecided(string bytes, bool? gone)
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("notes.txt", "n"));
        await File.WriteAllBytesAsync(Path.Combine(dir.Path, "in", "a.jpg"), Convert.FromHexString(bytes));
        NodeDefinition extract = PipelineBuilder.Node("MetadataExtract", new { keys = new[] { "EXIF:DateTaken" } });
        OriginalsForecast forecast = await SayAsync(dir, Chain(source, extract, Output(dir, "moved", "move")), ("a.jpg", Undecided), ("notes.txt", Undecided));
        if (gone is { } expected)
        {
            forecast.Gone.Any(g => g.EndsWith("a.jpg", StringComparison.Ordinal)).Should().Be(expected);
        }
    }

    [Fact]
    public async Task Tags_that_need_no_reading_leave_nothing_open()
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in", ("a.jpg", "a"));
        NodeDefinition extract = PipelineBuilder.Node("MetadataExtract", new { keys = new[] { "File:SizeBytes" } });
        await SayAsync(dir, Chain(source, extract, Output(dir, "moved", "move")), ("a.jpg", Delete));
    }

    /// <summary>The real run knows the camera, so the picture's name is another one than the dry run shows.</summary>
    [Fact]
    public async Task Name_only_the_picture_knows_may_be_the_name_of_an_original()
    {
        using var dir = new TempDirectory();
        NodeDefinition pictures = await SourceAsync(dir, "pictures", []);
        CreatePictureOfCamera(Path.Combine(dir.Path, "pictures", "z.jpg"), "Cam-");
        NodeDefinition texts = await SourceAsync(dir, "in", ("Cam-z.jpg", "b"));
        (NodeDefinition extract, NodeDefinition rename) = NameByCamera();
        NodeDefinition intoTexts = Output(dir, "in", "copy", overwrite: true);
        NodeDefinition moved = Output(dir, "moved", "move");
        PipelineGraph graph = Graph([pictures, texts, extract, rename, intoTexts, moved], (pictures, extract), (extract, rename), (rename, intoTexts), (texts, moved));
        OriginalsForecast forecast = await SayAsync(dir, graph, ("Cam-z.jpg", OriginalsForecast.Anything));
        forecast.Gone.Should().BeEmpty("the picture was saved under its name");
    }

    /// <summary>In the dry run z.jpg sorts behind t.txt; with the camera in its name it comes first and takes number 1.</summary>
    [Fact]
    public async Task Order_by_a_name_only_the_picture_knows_leaves_the_numbers_undecided()
    {
        using var dir = new TempDirectory();
        NodeDefinition pictures = await SourceAsync(dir, "pictures", []);
        CreatePictureOfCamera(Path.Combine(dir.Path, "pictures", "z.jpg"), "Cam-");
        NodeDefinition texts = await SourceAsync(dir, "texts", ("t.txt", "t"));
        await WriteAsync(dir, "moved", ("2.txt", "already here"));
        (NodeDefinition extract, NodeDefinition rename) = NameByCamera();
        NodeDefinition sort = PipelineBuilder.Node("Sort", new { field = "filename", direction = "asc" });
        NodeDefinition number = PipelineBuilder.Node("RenamePattern", new { pattern = "{counter}{ext}" });
        NodeDefinition moving = Output(dir, "moved", "move");
        PipelineGraph graph = Graph([pictures, texts, extract, rename, sort, number, moving], (pictures, extract), (extract, rename), (rename, sort), (texts, sort), (sort, number), (number, moving));
        OriginalsForecast forecast = await SayAsync(dir, graph, ("z.jpg", Undecided), ("t.txt", Undecided));
        forecast.Gone.Should().NotContain(g => g.EndsWith("t.txt", StringComparison.Ordinal), "its number led to a file that is already there");
    }

    [Theory]
    [MemberData(nameof(PreviewPipelineRows.PreviewRows), MemberType = typeof(PreviewPipelineRows))]
    public async Task Samples_and_templates_set_to_move_keep_the_dry_runs_word(string row)
    {
        using var dir = new TempDirectory();
        string root = Path.Combine(dir.Path, "root");
        PreviewPipelineRows.CreateFixture(Path.Combine(root, "input"));
        await File.WriteAllTextAsync(Path.Combine(root, "input", "broken.jpg"), "not a picture");
        PipelineGraph graph = await PreviewPipelineRows.LoadAsync(row, root);
        foreach (NodeDefinition output in graph.Nodes.Where(n => string.Equals(n.TypeKey, "FolderOutput", StringComparison.Ordinal)))
        {
            output.Config["mode"] = JsonSerializer.SerializeToElement("move");
            Directory.CreateDirectory(output.Config["path"].GetString()!);
        }

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, root);

        Report(dir, forecast);
        forecast.Contradictions().Should().BeEmpty();
        forecast.Said.Should().HaveCount(forecast.Dry.TotalFiles, "every original of these pipelines leads to a move");
    }

    // An earlier file may leave the name this one asks for, whatever made that uncertain; the file there is then replaced.
    [Theory]
    [InlineData("comparison", ClaimKind.MayReplace)]
    [InlineData("result of an earlier run", ClaimKind.MayReplace)]
    [InlineData("result of an earlier run, name left", ClaimKind.MayReplace)]
    [InlineData("picture that does not open", ClaimKind.MayReplace)]
    [InlineData("own original beside", ClaimKind.MayReplace)]
    [InlineData("taken backup name", ClaimKind.New)]
    [InlineData("overwrite off", ClaimKind.New)]
    public async Task File_an_earlier_one_may_leave_to_be_replaced_is_announced(string way, ClaimKind said)
    {
        using var dir = new TempDirectory();
        const string wanted = "x.txt";
        NodeDefinition rename = PipelineBuilder.Node("RenamePattern", new { pattern = "x{ext}" });
        PipelineGraph graph;
        switch (way)
        {
            case "result of an earlier run":
                // The first file may have been saved as x_1.txt before; the second file asks for that very name.
                await WriteAsync(dir, "out", (wanted, "two"), ("x_1.txt", "six"));
                NodeDefinition first = await SourceAsync(dir, "in", (wanted, "one"));
                NodeDefinition second = await SourceAsync(dir, "more", ("x_1.txt", "two"));
                NodeDefinition both = Output(dir, "out", "copy", overwrite: true);
                graph = Graph([first, second, both], (first, both), (second, both));
                break;
            case "result of an earlier run, name left":
                // x.txt is known to differ, so the first output looks for x_1.txt only and never wants the name x.txt.
                await WriteAsync(dir, "out", (wanted, "larger"), ("x_1.txt", "one"));
                graph = Fan(await SourceAsync(dir, "in", (wanted, "one")), Output(dir, "out", "copy"), Output(dir, "out", "copy", overwrite: true));
                break;
            case "picture that does not open":
                NodeDefinition pictures = await SourceAsync(dir, "in", ("a.png", "no picture"));
                TestFileFactory.CreateTestPng(Path.Combine(dir.Path, "in", "b.png"));
                await WriteAsync(dir, "out", ("x.png", "two"));
                graph = Chain(pictures, Resize(), rename, Output(dir, "out", "copy", overwrite: true));
                break;
            case "own original beside":
                // The second output's folder is the input folder, where the original already has the name beside.
                NodeDefinition own = await SourceAsync(dir, "in", (wanted, "two"), ("x_1.txt", "one"));
                NodeDefinition only = Filter("filename", "equals", "x_1.txt");
                NodeDefinition strip = PipelineBuilder.Node("RenameRegex", new { pattern = "_1", replacement = string.Empty });
                NodeDefinition careful = Output(dir, "in", "copy");
                NodeDefinition bold = Output(dir, "in", "copy", overwrite: true);
                graph = Graph([own, only, strip, careful, bold], (own, only), (only, strip), (strip, careful), (strip, bold));
                break;
            default:
                bool backup = way.StartsWith("taken", StringComparison.Ordinal);
                NodeDefinition source = await SourceAsync(dir, "in", (wanted, "one"));
                NodeDefinition other = await SourceAsync(dir, "more", ("x.txt.bak", "backup"));
                await WriteAsync(dir, "out", (wanted, "two"));
                NodeDefinition keeps = Output(dir, "out", "copy");
                NodeDefinition replaces = Output(dir, "out", "copy", overwrite: !way.StartsWith("overwrite", StringComparison.Ordinal), backup: backup);
                graph = backup
                    ? Graph([source, other, keeps, replaces], (other, keeps), (source, keeps), (source, replaces))
                    : Fan(source, keeps, replaces);
                break;
        }

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, dir.Path);

        Report(dir, forecast);
        foreach (FileJob job in forecast.Dry.Jobs)
        {
            _output.WriteLine($"  dry run: {Path.GetRelativePath(dir.Path, job.OriginalPath)} {job.Status} {job.FileName} {job.PreviewClaim} {job.PreviewMarker} {job.ErrorMessage}");
        }

        forecast.Contradictions().Should().BeEmpty();
        forecast.Dry.Jobs.OrderBy(j => j.OriginalNumber).ThenBy(j => j.OutputNumber).Last().PreviewClaim.Should().Be(said);
    }

    /// <summary>Same folder, nothing replaced: a picture that needs no change is kept, and nothing is saved under its name.</summary>
    [Theory]
    [InlineData(false, "a file with the name of one of its results is already there and is not replaced")]
    [InlineData(true, "one of its results is already there")]
    public async Task Kept_original_is_never_said_to_be_saved_over_when_nothing_is_saved(bool plain, string reason)
    {
        using var dir = new TempDirectory();
        NodeDefinition source = await SourceAsync(dir, "in");
        TestFileFactory.CreateTestPng(Path.Combine(dir.Path, "in", "a.png"));
        NodeDefinition step = plain ? PipelineBuilder.Node("Sort", new { field = "filename" }) : PipelineBuilder.Node("ImageConvert", new { format = "png" });

        OriginalsForecast forecast = await SayAsync(dir, Chain(source, step, Output(dir, "in", "move")), ("a.png", Keep));

        forecast.Dry.Jobs.Should().ContainSingle().Which.NodeLog.Should().Contain(l => l.StartsWith("Move: ", StringComparison.Ordinal) && l.Contains(reason, StringComparison.Ordinal));
        forecast.Live.AlreadyThere.Should().Be(1);
    }

    /// <summary>
    /// Pipelines nobody would draw: up to three sources, one of them a link, filters, sorts, renames and pictures that
    /// may not open, merged and split at random into outputs that share folders with each other and with the input.
    /// <c>FLOWFORGE_RANDOM_PIPELINES</c> asks for more of them than the suite draws.
    /// </summary>
    [Fact]
    public async Task Random_pipelines_keep_the_dry_runs_word()
    {
        int pipelines = int.TryParse(Environment.GetEnvironmentVariable("FLOWFORGE_RANDOM_PIPELINES"), NumberStyles.None, CultureInfo.InvariantCulture, out int asked) ? asked : 150;
        var said = new Dictionary<string, int>(StringComparer.Ordinal) { [Delete] = 0, [Keep] = 0, [Undecided] = 0, [Replace] = 0, [MayBeReplaced] = 0, [OriginalsForecast.Anything] = 0 };
        int goneOfUndecided = 0;
        int refused = 0;
        int traded = 0;
        int undated = 0;
        int guessed = 0;
        var wrong = new List<string>();
        for (int seed = 0; seed < pipelines; seed++)
        {
            using var dir = new TempDirectory();
            PipelineGraph graph = await RandomMovePipeline.CreateAsync(dir.Path, seed, dir.StagingRoot);
            OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, readDates: seed % 2 == 1);
            undated += forecast.Live.WithoutDateTaken;
            guessed += forecast.Dry.DatesNotRead ? 1 : 0;
            foreach (string verdict in forecast.Said.Values)
            {
                said[verdict]++;
            }

            refused += forecast.Live.Jobs.Count(j => j.ErrorMessage?.Contains("is a file of this run that stays where it is", StringComparison.Ordinal) == true);
            traded += forecast.Dry.Jobs.SelectMany(j => j.NodeLog).Count(l => l.Contains("trade names", StringComparison.Ordinal));
            goneOfUndecided += forecast.Said.Count(s => OriginalsForecast.Is(s.Value, Undecided) && forecast.Gone.Contains(s.Key));
            wrong.AddRange(forecast.Contradictions().Select(c => string.Create(CultureInfo.InvariantCulture, $"seed {seed}: {c.Replace(dir.Path, string.Empty, StringComparison.Ordinal)}")));
        }

        _output.WriteLine($"[random] pipelines={pipelines} to-delete={said[Delete]} kept={said[Keep]} undecided={said[Undecided]} of-which-gone={goneOfUndecided} replaced={said[Replace]} may-be-replaced={said[MayBeReplaced]} anything={said[OriginalsForecast.Anything]} refused={refused} traded={traded} undated={undated} guessed={guessed} contradictions={wrong.Count}");
        wrong.ForEach(_output.WriteLine);
        wrong.Should().BeEmpty();
        said.Values.Should().OnlyContain(count => count > 0, "each answer must be given to be tested");
        refused.Should().BePositive("a file that stays must have been wanted by another");
        traded.Should().BePositive("files must have traded names");
        undated.Should().BePositive("photos without a date must have been named after one");
        guessed.Should().BePositive("dry runs must have named photos without reading their dates");
        goneOfUndecided.Should().BeInRange(1, said[Undecided] - 1, "both outcomes must happen to what was left open");
    }

    private Task<OriginalsForecast> SayAsync(TempDirectory dir, PipelineGraph graph, params (string File, string Verdict)[] expected) =>
        SayAsync(dir, graph, trap: true, expected);

    private async Task<OriginalsForecast> SayAsync(TempDirectory dir, PipelineGraph graph, bool trap, params (string File, string Verdict)[] expected)
    {
        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, trap ? dir.Path : null);
        Report(dir, forecast);
        forecast.Contradictions().Should().BeEmpty();
        forecast.Said.Select(s => (Path.GetFileName(s.Key), s.Value)).Should().BeEquivalentTo(expected);
        return forecast;
    }

    private void Report(TempDirectory dir, OriginalsForecast forecast)
    {
        _output.WriteLine($"[originals] to-delete={forecast.Dry.OriginalsToDelete} undecided={forecast.Dry.OriginalsUndecided} gone={forecast.Gone.Count} of {forecast.Dry.TotalFiles}");
        foreach (string line in forecast.Dry.Jobs.SelectMany(j => j.NodeLog).Where(l => l.StartsWith("Move: ", StringComparison.Ordinal)))
        {
            _output.WriteLine(line);
        }

        foreach (FileJob job in forecast.Live.Jobs)
        {
            _output.WriteLine($"  real run: {Path.GetRelativePath(dir.Path, job.OriginalPath)} {job.Status} {job.FileName} {job.ErrorMessage}");
        }
    }

    private static async Task<NodeDefinition> SourceAsync(TempDirectory dir, string folder, params (string Name, string Content)[] files)
    {
        await WriteAsync(dir, folder, files);
        return PipelineBuilder.Node("FolderInput", new { path = Path.Combine(dir.Path, folder) });
    }

    private static async Task WriteAsync(TempDirectory dir, string folder, params (string Name, string Content)[] files)
    {
        string path = Directory.CreateDirectory(Path.Combine(dir.Path, folder)).FullName;
        foreach ((string name, string content) in files)
        {
            await File.WriteAllTextAsync(Path.Combine(path, name), content);
        }
    }

    private static NodeDefinition Output(TempDirectory dir, string folder, string mode, bool overwrite = false, bool backup = false)
    {
        string path = Directory.CreateDirectory(Path.Combine(dir.Path, folder)).FullName;
        return PipelineBuilder.Node("FolderOutput", new { path, mode, overwrite, enableBackup = backup });
    }

    private static NodeDefinition Filter(string field, string @operator, string value) =>
        PipelineBuilder.Node("Filter", new { conditions = new[] { new { field, @operator, value } } });

    private static (NodeDefinition Extract, NodeDefinition Rename) NameByCamera() =>
        (PipelineBuilder.Node("MetadataExtract", new { keys = new[] { "EXIF:CameraModel" } }),
            PipelineBuilder.Node("RenamePattern", new { pattern = "{meta:EXIF:CameraModel}{name}{ext}" }));

    private static void CreatePictureOfCamera(string path, string model) =>
        TestFileFactory.CreateTaggedImage(path, 16, 16, camera: model);

    private static NodeDefinition Resize() => PipelineBuilder.Node("ImageResize", new { width = 32 });

    private static PipelineGraph Fan(NodeDefinition source, params NodeDefinition[] outputs) =>
        Graph([source, .. outputs], [.. outputs.Select(o => (source, o))]);

    private static PipelineGraph Chain(params NodeDefinition[] nodes) => Graph(nodes, [.. nodes.Zip(nodes.Skip(1))]);

    private static PipelineGraph Graph(NodeDefinition[] nodes, params (NodeDefinition From, NodeDefinition To)[] wires)
    {
        var graph = new PipelineGraph();
        foreach (NodeDefinition node in nodes)
        {
            graph.Nodes.Add(node);
        }

        foreach ((NodeDefinition from, NodeDefinition to) in wires)
        {
            graph.Connections.Add(new Connection { FromNode = from.Id, ToNode = to.Id });
        }

        return graph;
    }
}
