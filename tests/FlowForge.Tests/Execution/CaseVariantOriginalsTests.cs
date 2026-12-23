using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>
/// Two paths that differ only in letter case are two originals where the disk holds two files, and one where it holds
/// one. Every test runs on both kinds of disk and expects what the disk it meets makes true.
/// </summary>
public class CaseVariantOriginalsTests
{
    private readonly ITestOutputHelper _output;

    public CaseVariantOriginalsTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task File_a_filter_drops_outlives_the_delivery_of_its_case_variant()
    {
        using var dir = new TempDirectory();
        bool twoFiles = CaseSensitivityProbe.IsCaseSensitive(dir.Path);
        string input = CreateFolder(dir, "in");
        await File.WriteAllTextAsync(Path.Combine(input, "A.txt"), "1");
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "22");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("Filter", LongerThanOneByte())
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "move" })
            .Build();

        OriginalsForecast forecast = await RunAsync(dir, graph, twoFiles);

        Directory.GetFiles(input).Select(File.ReadAllText).Should().Equal(twoFiles ? ["1"] : []);
        Directory.GetFiles(dir.OutputPath).Select(File.ReadAllText).Should().Equal("22");
        forecast.Said.Values.Should().BeEquivalentTo(twoFiles ? [OriginalsForecast.Keep, OriginalsForecast.Delete] : new[] { OriginalsForecast.Delete });
    }

    [Fact]
    public async Task Case_variants_whose_results_are_all_saved_are_both_deleted()
    {
        using var dir = new TempDirectory();
        bool twoFiles = CaseSensitivityProbe.IsCaseSensitive(dir.Path);
        string input = CreateFolder(dir, "in");
        await File.WriteAllTextAsync(Path.Combine(input, "A.txt"), "1");
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "22");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "move" })
            .Build();

        OriginalsForecast forecast = await RunAsync(dir, graph, twoFiles);

        Directory.GetFiles(input).Should().BeEmpty();
        Directory.GetFiles(dir.OutputPath).Select(File.ReadAllText).Should().BeEquivalentTo(twoFiles ? ["1", "22"] : new[] { "22" });
        forecast.Dry.OriginalsToDelete.Should().Be(twoFiles ? 2 : 1);
    }

    /// <summary>One source folder given in two spellings: one folder on some disks, two on others.</summary>
    [Fact]
    public async Task Folder_in_two_spellings_is_judged_by_what_is_on_the_disk()
    {
        using var dir = new TempDirectory();
        bool twoFiles = CaseSensitivityProbe.IsCaseSensitive(dir.Path);
        string[] folders = [CreateFolder(dir, "in"), CreateFolder(dir, "IN")];
        foreach (string folder in folders)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "x.txt"), "x");
        }

        // The second spelling's branch always fails: a longer file is in its place.
        string copies = CreateFolder(dir, "copies");
        await File.WriteAllTextAsync(Path.Combine(copies, "x.txt"), "longer");
        NodeDefinition first = PipelineBuilder.Node("FolderInput", new { path = folders[0] });
        NodeDefinition second = PipelineBuilder.Node("FolderInput", new { path = folders[1] });
        NodeDefinition move = PipelineBuilder.Node("FolderOutput", new { path = dir.OutputPath, mode = "move" });
        NodeDefinition copy = PipelineBuilder.Node("FolderOutput", new { path = copies, mode = "copy" });
        var graph = new PipelineGraph
        {
            Nodes = { first, second, move, copy },
            Connections =
            {
                new Connection { FromNode = first.Id, ToNode = move.Id },
                new Connection { FromNode = second.Id, ToNode = copy.Id },
            },
        };

        OriginalsForecast forecast = await RunAsync(dir, graph, twoFiles);

        forecast.Live.Failed.Should().Be(1);
        File.Exists(Path.Combine(folders[0], "x.txt")).Should().Be(!twoFiles, "one file stays while a branch of it fails");
        File.Exists(Path.Combine(folders[1], "x.txt")).Should().BeTrue();
    }

    /// <summary>A folder that may be entered but not listed does not tell which spellings it holds.</summary>
    [Fact]
    public async Task Case_variants_nobody_can_tell_apart_are_both_kept()
    {
        if (OperatingSystem.IsWindows())
        {
            _output.WriteLine("skipped: folder rights are set the Unix way here");
            return;
        }

        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string[] paths = [Path.Combine(input, "A.txt"), Path.Combine(input, "a.txt")];
        foreach (string path in paths)
        {
            await File.WriteAllTextAsync(path, "x");
        }

        UnixFileMode mode = File.GetUnixFileMode(input);
        File.SetUnixFileMode(input, UnixFileMode.UserExecute);
        try
        {
            if (Record.Exception(() => Directory.GetFiles(input)) is null)
            {
                _output.WriteLine("skipped: this user or this disk lists the folder all the same");
                return;
            }

            var lineages = new LineageCounter(new DestinationRegistry());
            FileJob[] jobs = [.. paths.Select(path => new FileJob { OriginalPath = path, ContentPath = path, CurrentPath = path })];
            Array.ForEach(jobs, job => lineages.AddOriginal(job));
            Array.ForEach(jobs, lineages.RecordMove);
            BranchEnd[] ends = [.. jobs.Select(lineages.Complete)];
            _output.WriteLine(string.Join(" | ", ends.Select(end => $"{end.Keep}: {string.Join(',', end.MovedOriginals.Select(Path.GetFileName))}")));
            ends.SelectMany(end => end.Keep == KeepReason.None ? end.MovedOriginals : []).Should().BeEmpty();
            ends[^1].Keep.Should().Be(KeepReason.MayBeAnotherFile);
        }
        finally
        {
            File.SetUnixFileMode(input, mode);
        }
    }

    private async Task<OriginalsForecast> RunAsync(TempDirectory dir, PipelineGraph graph, bool twoFiles)
    {
        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot);
        _output.WriteLine($"[case] two-files={twoFiles} said={string.Join(',', forecast.Said.Select(s => $"{Path.GetFileName(s.Key)}:{s.Value}"))} gone={string.Join(',', forecast.Gone.Select(Path.GetFileName))} contradictions={string.Join(" | ", forecast.Contradictions())}");
        forecast.Contradictions().Should().BeEmpty();
        return forecast;
    }

    private static object LongerThanOneByte() => new { conditions = new[] { new { field = "size", @operator = "greaterthan", value = "1" } } };

    private static string CreateFolder(TempDirectory dir, string name) => Directory.CreateDirectory(Path.Combine(dir.Path, name)).FullName;
}
