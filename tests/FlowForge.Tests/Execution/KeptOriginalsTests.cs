using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Outputs;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>
/// An input file the run leaves alone keeps its bytes and its name, whatever the results of other files are called, and
/// one that is replaced has its own result saved first.
/// </summary>
public class KeptOriginalsTests
{
    private readonly ITestOutputHelper _output;

    public KeptOriginalsTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("copy", false)]
    [InlineData("copy", true)]
    [InlineData("move", false)]
    [InlineData("move", true)]
    public async Task File_a_filter_drops_is_not_replaced(string mode, bool backup)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        PipelineGraph graph = Chain(Input(data), Only("b.txt"), Rename("^b", "a"), InPlace(data, mode, backup));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
        foreach (ExecutionResult result in new[] { forecast.Dry, forecast.Live })
        {
            Job(result, "a.txt").Status.Should().Be(FileJobStatus.Skipped);
            FileJob refused = Job(result, "b.txt");
            refused.Status.Should().Be(FileJobStatus.Failed);
            refused.ErrorMessage.Should().EndWith(Stays("a.txt"));
            refused.PreviewClaim.Should().BeNull("nothing is replaced");
        }
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task Picture_that_does_not_open_is_not_replaced(string mode)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.jpg", "not a picture"));
        TestFileFactory.CreateTestImage(Path.Combine(data, "b.jpg"));
        byte[] photo = await File.ReadAllBytesAsync(Path.Combine(data, "b.jpg"));
        NodeDefinition compress = PipelineBuilder.Node("ImageCompress", new { quality = 80 });
        PipelineGraph graph = Chain(Input(data), compress, PipelineBuilder.Node("RenamePattern", new { pattern = "a{ext}" }), InPlace(data, mode));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Directory.GetFiles(data).Should().HaveCount(2);
        (await File.ReadAllTextAsync(Path.Combine(data, "a.jpg"))).Should().Be("not a picture");
        (await File.ReadAllBytesAsync(Path.Combine(data, "b.jpg"))).Should().Equal(photo);
        forecast.Live.Failed.Should().Be(2);
        Job(forecast.Live, "b.jpg").ErrorMessage.Should().EndWith(Stays("a.jpg"));
    }

    /// <summary>A dry run opens no picture, so it cannot promise that the name of one becomes free.</summary>
    [Theory]
    [InlineData(false, ClaimKind.MayReplace)]
    [InlineData(true, ClaimKind.MayReplaceWithBackup)]
    public async Task Dry_run_leaves_open_whether_a_picture_gives_its_name_up(bool backup, ClaimKind expected)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.png", "not a picture"));
        string other = await FilesAsync(dir, "other", ("b.png", "saved as it is"));
        NodeDefinition pictures = Input(data);
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition away = Rename("^a", "c");
        NodeDefinition unchanged = Input(other);
        NodeDefinition onto = Rename("^b", "a");
        NodeDefinition output = InPlace(data, backup: backup);
        PipelineGraph graph = Graph([pictures, resize, away, unchanged, onto, output], (pictures, resize), (resize, away), (away, output), (unchanged, onto), (onto, output));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        FileJob open = Job(forecast.Dry, "b.png");
        open.PreviewClaim.Should().Be(expected);
        open.NodeLog.Should().ContainSingle(line => line.StartsWith("FolderOutput: ", StringComparison.Ordinal))
            .Which.Should().EndWith("a.png' is a file of this run, replaced only if all of its own results are saved [dry-run]");
        Job(forecast.Live, "b.png").ErrorMessage.Should().EndWith(Stays("a.png"));
        Contents(data).Should().BeEquivalentTo(["a.png=not a picture"]);
    }

    /// <summary>Whether c.png replaces b.png hangs on b.png replacing a.png, a picture, and is looked at first.</summary>
    [Fact]
    public async Task Dry_run_leaves_the_whole_chain_open_behind_a_picture()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.png", "not a picture"));
        string other = await FilesAsync(dir, "other", ("b.png", "saved as it is"));
        string third = await FilesAsync(dir, "third", ("c.png", "last"));
        NodeDefinition pictures = Input(data);
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition away = Rename("^a", "c");
        NodeDefinition second = Input(other);
        NodeDefinition ontoA = Rename("^b", "a");
        NodeDefinition last = Input(third);
        NodeDefinition ontoB = Rename("^c", "b");
        NodeDefinition toData = InPlace(data);
        NodeDefinition toOther = InPlace(other);
        PipelineGraph graph = Graph(
            [pictures, resize, away, second, ontoA, last, ontoB, toData, toOther],
            (last, ontoB), (ontoB, toOther), (second, ontoA), (ontoA, toData), (pictures, resize), (resize, away), (away, toData));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Job(forecast.Dry, "c.png").PreviewClaim.Should().Be(ClaimKind.MayReplace);
        Job(forecast.Live, "c.png").ErrorMessage.Should().EndWith(Stays("b.png"));
        Contents(other).Should().BeEquivalentTo(["b.png=saved as it is"]);
    }

    /// <summary>Two files trade names, but a.png has a small version too, and is no picture: no second name is ever made.</summary>
    [Fact]
    public async Task Dry_run_promises_no_second_name_when_a_picture_may_not_open()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.png", "not a picture"), ("b.png", "saved as it is"));
        NodeDefinition source = Input(data);
        NodeDefinition first = Rename("^b", "x");
        NodeDefinition second = Rename("^a", "b");
        NodeDefinition third = Rename("^x", "a");
        NodeDefinition trading = InPlace(data);
        NodeDefinition onlyA = Only("a.png");
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition small = Output(Path.Combine(dir.Path, "small"));
        PipelineGraph graph = Graph(
            [source, first, second, third, trading, onlyA, resize, small],
            (source, first), (first, second), (second, third), (third, trading), (source, onlyA), (onlyA, resize), (resize, small));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        FileJob[] traded = [.. forecast.Dry.Jobs.Where(j => j.PreviewClaim == ClaimKind.MayReplace)];
        traded.Should().HaveCount(2);
        traded.SelectMany(j => j.NodeLog).Should().NotContain(line => line.Contains("second name", StringComparison.Ordinal));
        Contents(data).Should().BeEquivalentTo(["a.png=not a picture", "b.png=saved as it is"]);
    }

    /// <summary>One output finds a.txt already there and another saves it: the first says nothing of its own was saved there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_one_output_found_already_there_is_not_replaced_when_another_saved_it(bool overwrite)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        string earlier = await FilesAsync(dir, "earlier", ("a.txt", "A"));
        NodeDefinition source = Input(data);
        NodeDefinition onlyA = Only("a.txt");
        NodeDefinition onlyB = Only("b.txt");
        NodeDefinition rename = Rename("^b", "a");
        NodeDefinition finding = PipelineBuilder.Node("FolderOutput", new { path = earlier, overwrite });
        NodeDefinition saving = Output(Path.Combine(dir.Path, "saved"));
        NodeDefinition replacing = InPlace(data);
        PipelineGraph graph = Graph(
            [source, onlyA, onlyB, rename, finding, saving, replacing],
            (source, onlyA), (onlyA, finding), (onlyA, saving), (source, onlyB), (onlyB, rename), (rename, replacing));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
        forecast.Live.AlreadyThere.Should().Be(1);
        forecast.Live.Succeeded.Should().Be(1);
        ReplacerIn(forecast.Live).ErrorMessage.Should().EndWith(Stays("a.txt"));
        FileJob foretold = ReplacerIn(forecast.Dry);
        if (overwrite)
        {
            foretold.PreviewClaim.Should().Be(ClaimKind.MayReplace, "a file that differs would have been replaced, and a.txt then saved");
        }
        else
        {
            foretold.ErrorMessage.Should().EndWith(Stays("a.txt"));
        }

        // The filter for a.txt drops the other branch of b.txt.
        static FileJob ReplacerIn(ExecutionResult result) => result.Jobs.Single(j => j.OriginalPath.EndsWith("b.txt", StringComparison.Ordinal) && j.Status != FileJobStatus.Skipped);
    }

    /// <summary>The copy of a.txt is saved elsewhere, but its other result is refused there, so a.txt still counts.</summary>
    [Fact]
    public async Task File_with_one_failed_result_of_two_is_not_replaced()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        string full = await FilesAsync(dir, "full", ("a.txt", "another file"));
        NodeDefinition source = Input(data);
        NodeDefinition onlyA = Only("a.txt");
        NodeDefinition onlyB = Only("b.txt");
        NodeDefinition rename = Rename("^b", "a");
        NodeDefinition saved = Output(Path.Combine(dir.Path, "saved"));
        NodeDefinition refusing = Output(full);
        NodeDefinition replacing = InPlace(data);
        PipelineGraph graph = Graph(
            [source, onlyA, onlyB, rename, saved, refusing, replacing],
            (source, onlyA), (onlyA, saved), (onlyA, refusing), (source, onlyB), (onlyB, rename), (rename, replacing));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
        forecast.Dry.Jobs.Concat(forecast.Live.Jobs).Count(j => j.ErrorMessage?.EndsWith(Stays("a.txt"), StringComparison.Ordinal) == true).Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Second_output_that_saves_the_file_lets_its_name_go(bool alreadyThere)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        string saved = await FilesAsync(dir, "saved", alreadyThere ? [("a.txt", "A")] : []);
        NodeDefinition source = Input(data);
        NodeDefinition onlyB = Only("b.txt");
        NodeDefinition rename = Rename("^b", "a");
        NodeDefinition saving = Output(saved);
        NodeDefinition replacing = InPlace(data);
        PipelineGraph graph = Graph([source, onlyB, rename, saving, replacing], (source, saving), (source, onlyB), (onlyB, rename), (rename, replacing));

        await CompareAsync(dir, graph);

        // A file found already there was not saved by this run, so nothing of it is given up.
        Contents(data).Should().BeEquivalentTo([alreadyThere ? "a.txt=A" : "a.txt=from b", "b.txt=from b"]);
        Contents(saved).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
    }

    /// <summary>The disk cannot say which file a link to itself is, so the file stays, and no other file with it.</summary>
    [Fact]
    public async Task Input_the_disk_cannot_resolve_stays_and_is_no_other_file()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"));
        string loop = Path.Combine(data, "loop.txt");
        LinkFactory.CreateFileSymlink(loop, loop);
        var counter = new LineageCounter(new DestinationRegistry(), dryRun: false);
        var job = new FileJob { OriginalPath = loop, CurrentPath = loop };
        counter.AddOriginal(job);
        counter.AddDelivery(job, new DestinationClaim(Path.Combine(data, "b.txt"), ClaimKind.New, BackupPath: null));

        counter.StayOf(counter.OriginalNamed(loop)!).Should().Be(Stay.Certain);
        counter.OriginalNamed(Path.Combine(data, "a.txt")).Should().BeNull();
    }

    /// <summary>b.txt may not take the place of a.txt, so it stays too, and c.txt may not take its place either.</summary>
    [Fact]
    public async Task Refused_file_stays_and_is_not_replaced_either()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"), ("c.txt", "from c, longer"));
        PipelineGraph graph = Chain(
            Input(data),
            PipelineBuilder.Node("Filter", new { conditions = new[] { new { field = "size", @operator = "greaterthan", value = "1" } } }),
            Rename("^b", "a"),
            Rename("^c", "b"),
            InPlace(data, "move"));

        OriginalsForecast forecast = await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=from c, longer"]);
        Job(forecast.Dry, "c.txt").ErrorMessage.Should().EndWith(Stays("b.txt"));
        Job(forecast.Live, "c.txt").ErrorMessage.Should().EndWith(Stays("b.txt"));
    }

    /// <summary>The output folder is the input folder under another path, so no two paths of the run are spelled alike.</summary>
    [Fact]
    public async Task Dropped_file_reached_through_a_link_is_not_replaced()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        string alias = Path.Combine(dir.Path, "alias");
        await LinkFactory.CreateDirectoryLinkAsync(alias, data);
        PipelineGraph graph = Chain(Input(alias), Only("b.txt"), Rename("^b", "a"), InPlace(data));

        await CompareAsync(dir, graph);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b"]);
    }

    /// <summary>The full-size copy cannot be saved, so the small picture may not take the place of the only full-size one.</summary>
    [Fact]
    public async Task Own_result_does_not_replace_a_file_whose_other_result_failed()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data");
        string photo = Path.Combine(data, "a.png");
        TestFileFactory.CreateTestPng(photo, 200, 200);
        byte[] before = await File.ReadAllBytesAsync(photo);
        string archive = await FilesAsync(dir, "archive", ("a.png", "another file"));
        NodeDefinition source = Input(data);
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 8 });
        NodeDefinition archiving = Output(archive);
        NodeDefinition replacing = InPlace(data);

        await CompareAsync(dir, Graph([source, resize, archiving, replacing], (source, archiving), (source, resize), (resize, replacing)));

        (await File.ReadAllBytesAsync(photo)).Should().Equal(before);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task File_whose_own_delivery_fails_later_is_not_replaced(int maxConcurrency)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"), ("c.txt", "longer than both"));
        PipelineGraph graph = Chain(Input(data), Rename("^c", "d"), Rename("^b", "c"), Rename("^a", "b"), InPlace(data, "move"));

        ExecutionResult result = await RunAsync(dir, graph, job => job.OriginalPath.EndsWith("b.txt", StringComparison.Ordinal) ? throw new IOException("no room") : false, maxConcurrency);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=longer than both", "d.txt=longer than both"]);
        Job(result, "a.txt").ErrorMessage.Should().EndWith(Stays("b.txt"));
        Job(result, "b.txt").ErrorMessage.Should().EndWith("no room");
        Job(result, "c.txt").Status.Should().Be(FileJobStatus.Succeeded);
    }

    /// <summary>The run is cancelled between the delivery of b.txt and the one that takes its name.</summary>
    [Fact]
    public async Task Cancel_between_two_deliveries_loses_no_file()
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        PipelineGraph graph = Chain(Input(data), Rename("^b", "c"), Rename("^a", "b"), InPlace(data));

        await CancelBeforeAsync(dir, graph, delivery: 1);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=from b"]);
    }

    /// <summary>a.txt is saved as c.txt, then someone works on it before b.txt takes its name. b.txt stays, so d.txt does too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_changed_after_its_own_delivery_is_not_replaced(bool backup)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"), ("d.txt", "from d, longer"));
        PipelineGraph graph = Chain(Input(data), Rename("^a", "c"), Rename("^b", "a"), Rename("^d", "b"), InPlace(data, backup: backup));

        ExecutionResult result = await RunAsync(dir, graph, job =>
        {
            if (Path.GetFileName(job.OriginalPath) is "b.txt")
            {
                File.WriteAllText(Path.Combine(data, "a.txt"), "an hour of work");
            }

            return false;
        });

        Contents(data).Should().BeEquivalentTo(["a.txt=an hour of work", "b.txt=from b", "c.txt=A", "d.txt=from d, longer"]);
        Job(result, "b.txt").ErrorMessage.Should().EndWith(Changed("a.txt"));
        Job(result, "d.txt").ErrorMessage.Should().EndWith(Stays("b.txt"));
    }

    [Fact]
    public async Task Names_that_go_round_get_no_second_name_when_a_file_changed()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        PipelineGraph graph = Chain(
            Input(data), PipelineBuilder.Node(OriginalChangingTransform.RegisteredTypeKey, new { }), Rename("^c", "x"), Rename("^b", "c"), Rename("^a", "b"), Rename("^x", "a"), InPlace(data));
        int links = 0;

        ExecutionResult result = await RunAsync(dir, graph, _ => false, linkOriginal: (path, name) =>
        {
            links++;
            return HardLink.TryCreate(path, name);
        });

        links.Should().Be(0);
        result.Failed.Should().Be(3);
        result.Jobs.Should().ContainSingle(j => j.ErrorMessage!.EndsWith(Changed("b.txt"), StringComparison.Ordinal));
        Contents(data).Should().BeEquivalentTo(["a.txt=A AND MORE", "b.txt=from b AND MORE", "c.txt=third file AND MORE"]);
    }

    /// <summary>b.txt is replaced already when someone saves a.txt, in place or as a new file. That work stays, and b.txt comes back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_changed_while_names_go_round_is_not_replaced(bool asNewFile)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        int deliveries = 0;

        ExecutionResult result = await RunAsync(dir, Round(data, "copy"), _ =>
        {
            if (deliveries++ == 1)
            {
                Save(Path.Combine(data, "a.txt"), "an hour of work", asNewFile);
            }

            return false;
        });

        result.Failed.Should().Be(3);
        result.Jobs.Should().ContainSingle(j => j.ErrorMessage!.EndsWith(Changed("a.txt"), StringComparison.Ordinal));
        string[] kept = [.. Directory.GetFiles(data, "*.kept")];
        Contents(data).Where(entry => !entry.Contains(".kept=", StringComparison.Ordinal)).Should().BeEquivalentTo(["a.txt=an hour of work", "b.txt=from b", "c.txt=third file"]);
        kept.Select(File.ReadAllText).Should().BeEquivalentTo(asNewFile ? ["A"] : Array.Empty<string>(), "the file as it was has no other name any more");
    }

    [Theory]
    [InlineData("copy", false, false)]
    [InlineData("move", false, false)]
    [InlineData("move", true, false)]
    [InlineData("move", false, true)]
    public async Task Names_that_go_round_are_all_exchanged(string mode, bool backup, bool noHardLinks)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        var stamp = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(data, "a.txt"), stamp);

        ExecutionResult result = await RunAsync(dir, Round(data, mode, backup), _ => false, linkOriginal: noHardLinks ? (_, _) => false : null);

        result.Succeeded.Should().Be(3);
        string[] rotated = ["a.txt=third file", "b.txt=A", "c.txt=from b"];
        string[] backups = ["a.txt.bak=A", "b.txt.bak=from b", "c.txt.bak=third file"];
        Contents(data).Should().BeEquivalentTo(backup ? [.. rotated, .. backups] : rotated);
        File.GetLastWriteTimeUtc(Path.Combine(data, "b.txt")).Should().Be(stamp);
        Directory.Exists(dir.StagingRoot).Should().BeFalse("the next run empties that folder, so no original may depend on it");
    }

    /// <summary>One of three files that trade names cannot be saved, or the run is cancelled there: all are put back.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task Names_that_go_round_are_put_back_when_one_file_is_not_saved(int delivery, bool cancelled)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        PipelineGraph graph = Round(data, "move");
        if (cancelled)
        {
            await CancelBeforeAsync(dir, graph, delivery);
        }
        else
        {
            int deliveries = 0;
            ExecutionResult result = await RunAsync(dir, graph, _ => deliveries++ == delivery ? throw new IOException("no room") : false);
            result.Failed.Should().Be(3);
            result.Jobs.Count(j => j.ErrorMessage!.EndsWith("no room", StringComparison.Ordinal)).Should().Be(1);
            result.Jobs.Count(j => j.ErrorMessage!.EndsWith("so every one of them stays as it was.", StringComparison.Ordinal)).Should().Be(2);
        }

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=third file"]);
    }

    /// <summary>While names go round, the bytes of every file are in the folder, also if the run ends there and then.</summary>
    [Fact]
    public async Task Names_that_go_round_leave_every_file_in_the_folder_at_every_step()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        var missing = new List<string>();

        await RunAsync(dir, Round(data, "copy"), _ =>
        {
            string[] there = [.. Directory.GetFiles(data).Select(File.ReadAllText)];
            missing.AddRange(new[] { "A", "from b", "third file" }.Except(there, StringComparer.Ordinal));
            return false;
        });

        missing.Should().BeEmpty();
    }

    [Fact]
    public async Task Names_that_go_round_stay_when_no_copy_can_be_kept()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);

        ExecutionResult result = await RunAsync(dir, Round(data, "move"), _ => false, linkOriginal: (_, _) => false, createCopy: _ => throw new IOException("no copy today"));

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=third file"]);
        result.Failed.Should().Be(3);
        result.Jobs.Should().ContainSingle(j => j.ErrorMessage!.Contains("no copy today", StringComparison.Ordinal));
    }

    /// <summary>Something else has the name by the time the file is to be put back; its bytes stay under the other name.</summary>
    [Fact]
    public async Task Original_that_cannot_be_put_back_is_named()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        int deliveries = 0;

        ExecutionResult result = await RunAsync(dir, Round(data, "copy"), _ =>
        {
            if (deliveries++ == 0)
            {
                return false;
            }

            string taken = Path.Combine(data, "b.txt");
            File.Delete(taken);
            Directory.CreateDirectory(Path.Combine(taken, "in the way"));
            throw new IOException("no room");
        });

        string kept = Directory.GetFiles(data, "b.txt.*").Should().ContainSingle().Subject;
        (await File.ReadAllTextAsync(kept)).Should().Be("from b");
        Job(result, "b.txt").ErrorMessage.Should().Contain($"'{kept}'");
        (await File.ReadAllTextAsync(Path.Combine(data, "a.txt"))).Should().Be("A");
        (await File.ReadAllTextAsync(Path.Combine(data, "c.txt"))).Should().Be("third file");
    }

    /// <summary>The run saved b.txt, someone then put another file there, and the run has to go back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_that_came_from_elsewhere_is_not_replaced_when_names_are_put_back(bool cancelled)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        using var cancel = new CancellationTokenSource();
        int deliveries = 0;
        ExecutionResult? result = null;
        Func<Task> run = async () => result = await RunAsync(
            dir,
            Round(data, "copy"),
            _ =>
            {
                if (deliveries++ == 0)
                {
                    return false;
                }

                Save(Path.Combine(data, "b.txt"), "someone else's", asNewFile: true);
                if (!cancelled)
                {
                    throw new IOException("no room");
                }

                cancel.Cancel();
                return false;
            },
            ct: cancel.Token);

        if (cancelled)
        {
            await run.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            await run();
        }

        string kept = Directory.GetFiles(data, "*.kept").Should().ContainSingle().Subject;
        Path.GetFileName(kept).Should().StartWith("b.txt.");
        KeptName.Is(kept).Should().BeTrue("the next run must know it for an original");
        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=someone else's", "c.txt=third file", $"{Path.GetFileName(kept)}=from b"]);
        if (result is not null)
        {
            Job(result, "b.txt").ErrorMessage.Should().Contain($"'{kept}'");
        }
    }

    [Fact]
    public async Task Original_whose_name_became_free_gets_it_back()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        int deliveries = 0;

        await RunAsync(dir, Round(data, "copy"), _ =>
        {
            if (deliveries++ == 0)
            {
                return false;
            }

            File.Delete(Path.Combine(data, "b.txt"));
            throw new IOException("no room");
        });

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=third file"]);
    }

    /// <summary>A second name costs no room where the disk has hard links, on Windows too.</summary>
    [Fact]
    public async Task Names_that_go_round_need_no_copy()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);

        ExecutionResult result = await RunAsync(dir, Round(data, "copy"), _ => false, createCopy: _ => throw new IOException("no copy today"));

        result.Succeeded.Should().Be(3);
    }

    /// <summary>What Windows keeps beside a file's bytes, such as where a download came from, comes back with it.</summary>
    [Fact]
    public async Task Original_put_back_keeps_its_alternate_streams()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        string stream = Path.Combine(data, "b.txt") + ":note";
        await File.WriteAllTextAsync(stream, "a note");

        await CancelBeforeAsync(dir, Round(data, "copy"), delivery: 1);

        (await File.ReadAllTextAsync(stream)).Should().Be("a note");
    }

    /// <summary>Whatever file has the name, the same people may open it as before.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Names_that_go_round_keep_their_rights(bool noHardLinks, bool backup)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        FileRights.MakePrivate(Path.Combine(data, "a.txt"));
        string[] files = Directory.GetFiles(data);
        string[] rights = [.. files.Select(FileRights.Of)];

        ExecutionResult result = await RunAsync(dir, Round(data, "copy", backup), _ => false, linkOriginal: noHardLinks ? (_, _) => false : null);

        result.Succeeded.Should().Be(3);
        files.Select(FileRights.Of).Should().Equal(rights);
    }

    /// <summary>Whoever opens a copy in the moment before it has its rights could read on after it.</summary>
    [Fact]
    public async Task Kept_copy_is_made_for_its_owner_only()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        var usual = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance);
        var made = new List<string>();

        ExecutionResult result = await RunAsync(
            dir,
            Round(data, "copy"),
            _ => false,
            linkOriginal: (_, _) => false,
            createCopy: path =>
            {
                Stream copy = usual.CreateKeptCopy(path);
                made.Add(FileRights.Of(path));
                return copy;
            });

        result.Succeeded.Should().Be(3);
        made.Should().Equal(Enumerable.Repeat((UnixFileMode.UserRead | UnixFileMode.UserWrite).ToString(), 3));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Original_put_back_has_its_own_rights(bool noHardLinks, bool nameIsFree)
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        string original = Path.Combine(data, "b.txt");
        FileRights.MakePrivate(original);
        string rights = FileRights.Of(original);
        int deliveries = 0;

        await RunAsync(
            dir,
            Round(data, "copy"),
            _ =>
            {
                if (deliveries++ == 0)
                {
                    return false;
                }

                if (nameIsFree)
                {
                    File.Delete(original);
                }

                throw new IOException("no room");
            },
            linkOriginal: noHardLinks ? (_, _) => false : null);

        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=third file"]);
        FileRights.Of(original).Should().Be(rights);
    }

    /// <summary>Windows replaces no read-only file and deletes no read-only name, so none may be left behind.</summary>
    [Fact]
    public async Task Read_only_files_that_trade_names_stay_and_leave_nothing_behind()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        string[] files = Directory.GetFiles(data);
        Array.ForEach(files, file => File.SetAttributes(file, FileAttributes.ReadOnly));

        ExecutionResult result = await RunAsync(dir, Round(data, "copy"), _ => false);

        Array.ForEach(Directory.GetFiles(data), file => File.SetAttributes(file, FileAttributes.Normal));
        result.Failed.Should().Be(3);
        Contents(data).Should().BeEquivalentTo(["a.txt=A", "b.txt=from b", "c.txt=third file"]);
    }

    /// <summary>The second names are on disk before the first file takes a name, so a power cut leaves every original one.</summary>
    [Fact]
    public async Task Second_names_are_on_disk_before_the_first_name_goes()
    {
        using var dir = new TempDirectory();
        string data = await RoundAsync(dir);
        var events = new List<string>();

        await RunAsync(
            dir,
            Round(data, "copy"),
            job =>
            {
                events.Add($"deliver {Path.GetFileName(job.OriginalPath)}");
                return false;
            },
            syncFolder: folder => events.Add($"{Path.GetFileName(folder)} with {Directory.GetFiles(folder, "*.kept").Length} second names"));

        events.Should().Equal(
            "data with 3 second names", "deliver a.txt", "data with 3 second names", "deliver c.txt", "data with 3 second names", "deliver b.txt", "data with 3 second names");
    }

    /// <summary>The name of a file goes only once its own result is on the disk, not merely handed to the system.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Copies_wait_for_the_disk_when_an_input_is_replaced(bool replaced)
    {
        using var dir = new TempDirectory();
        string data = await FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"));
        PipelineGraph graph = Chain(Input(data), Rename("^b", "c"), Rename("^a", replaced ? "b" : "d"), InPlace(data));
        int flushed = 0;

        await RunAsync(dir, graph, _ => false, onFlush: () => Interlocked.Increment(ref flushed));

        flushed.Should().Be(replaced ? 2 : 0);
    }

    private static string Stays(string name) => $"'{name}' is a file of this run that stays where it is, so it was not replaced.";

    private static string Changed(string name) => $"'{name}' was changed during the run, so it was not replaced.";

    /// <summary>What another program does: it writes into the file, or puts a new one in its place.</summary>
    private static void Save(string path, string content, bool asNewFile)
    {
        if (asNewFile)
        {
            File.Delete(path);
        }

        File.WriteAllText(path, content);
    }

    private static FileJob Job(ExecutionResult result, string original) =>
        result.Jobs.Should().ContainSingle(j => string.Equals(Path.GetFileName(j.OriginalPath), original, StringComparison.Ordinal)).Subject;

    private static IEnumerable<string> Contents(string folder) =>
        Directory.GetFiles(folder).Select(path => $"{Path.GetFileName(path)}={File.ReadAllText(path)}");

    private static Task<string> RoundAsync(TempDirectory dir) => FilesAsync(dir, "data", ("a.txt", "A"), ("b.txt", "from b"), ("c.txt", "third file"));

    /// <summary>a.txt becomes b.txt, b.txt becomes c.txt and c.txt becomes a.txt.</summary>
    private static PipelineGraph Round(string data, string mode, bool backup = false) =>
        Chain(Input(data), Rename("^c", "x"), Rename("^b", "c"), Rename("^a", "b"), Rename("^x", "a"), InPlace(data, mode, backup));

    private static async Task<string> FilesAsync(TempDirectory dir, string folder, params (string Name, string Content)[] files)
    {
        string path = Directory.CreateDirectory(Path.Combine(dir.Path, folder)).FullName;
        foreach ((string name, string content) in files)
        {
            await File.WriteAllTextAsync(Path.Combine(path, name), content);
        }

        return path;
    }

    private static NodeDefinition Input(string path) => PipelineBuilder.Node("FolderInput", new { path });

    private static NodeDefinition Output(string path) => PipelineBuilder.Node("FolderOutput", new { path });

    private static NodeDefinition InPlace(string path, string mode = "copy", bool backup = false) =>
        PipelineBuilder.Node("FolderOutput", new { path, mode, overwrite = true, enableBackup = backup });

    private static NodeDefinition Only(string name) =>
        PipelineBuilder.Node("Filter", new { conditions = new[] { new { field = "filename", @operator = "equals", value = name } } });

    private static NodeDefinition Rename(string pattern, string replacement) => PipelineBuilder.Node("RenameRegex", new { pattern, replacement });

    private static PipelineGraph Chain(params NodeDefinition[] nodes) => Graph(nodes, [.. nodes.Zip(nodes.Skip(1))]);

    private static PipelineGraph Graph(NodeDefinition[] nodes, params (NodeDefinition From, NodeDefinition To)[] wires) => new()
    {
        Nodes = [.. nodes],
        Connections = [.. wires.Select(wire => new Connection { FromNode = wire.From.Id, ToNode = wire.To.Id })],
    };

    private async Task<OriginalsForecast> CompareAsync(TempDirectory dir, PipelineGraph graph)
    {
        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot);
        foreach (FileJob job in forecast.Dry.Jobs.Concat(forecast.Live.Jobs))
        {
            _output.WriteLine($"{Path.GetFileName(job.OriginalPath)} {job.Status} {job.FileName} {job.PreviewClaim} {job.PreviewMarker} {job.ErrorMessage}");
        }

        forecast.Contradictions().Should().BeEmpty();
        return forecast;
    }

    private async Task<ExecutionResult> RunAsync(
        TempDirectory dir,
        PipelineGraph graph,
        Func<FileJob, bool> beforeDelivery,
        int maxConcurrency = 1,
        Func<string, string, bool>? linkOriginal = null,
        Func<string, Stream>? createCopy = null,
        Action? onFlush = null,
        Action<string>? syncFolder = null,
        CancellationToken ct = default)
    {
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register(OriginalChangingTransform.RegisteredTypeKey, () => new OriginalChangingTransform(grows: true), "Original Changing", NodeCategory.Transform, () => []);
        registry.Register("FolderOutput", () => new WatchedOutput(beforeDelivery, onFlush), "Folder Output", NodeCategory.Output, () => FolderOutputNode.ConfigSchema);
        var usual = new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance);
        var runner = new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, maxConcurrency, dir.StagingRoot)
        {
            LinkOriginal = linkOriginal ?? usual.LinkOriginal,
            CreateKeptCopy = createCopy ?? usual.CreateKeptCopy,
            SyncFolder = syncFolder ?? usual.SyncFolder,
        };
        ExecutionResult result = await runner.RunAsync(graph, ct: ct);
        foreach (FileJob job in result.Jobs)
        {
            _output.WriteLine($"{Path.GetFileName(job.OriginalPath)} {job.Status} {job.FileName} {job.ErrorMessage}");
        }

        return result;
    }

    private async Task CancelBeforeAsync(TempDirectory dir, PipelineGraph graph, int delivery)
    {
        using var cancel = new CancellationTokenSource();
        int deliveries = 0;
        Func<Task> run = () => RunAsync(
            dir,
            graph,
            _ =>
            {
                if (deliveries++ == delivery)
                {
                    cancel.Cancel();
                }

                return false;
            },
            ct: cancel.Token);
        await run.Should().ThrowAsync<OperationCanceledException>();
        deliveries.Should().Be(delivery + 1);
    }

    /// <summary>A Folder Output that calls back before each delivery, which the callback may fail or cancel.</summary>
    private sealed class WatchedOutput(Func<FileJob, bool> beforeDelivery, Action? onFlush) : IOutputNode
    {
        private readonly FolderOutputNode _inner = new(NullLogger<FolderOutputNode>.Instance) { FlushToDisk = _ => onFlush?.Invoke() };

        public string TypeKey => _inner.TypeKey;

        public bool MovesOriginals => _inner.MovesOriginals;

        public string? ReplacesFilesIn => _inner.ReplacesFilesIn;

        public void Configure(IDictionary<string, JsonElement> config) => _inner.Configure(config);

        public Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default) =>
            _inner.ClaimDestinationAsync(job, context, ct);

        public Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default)
        {
            beforeDelivery(job);
            return _inner.ConsumeAsync(job, claim, context, ct);
        }
    }
}
