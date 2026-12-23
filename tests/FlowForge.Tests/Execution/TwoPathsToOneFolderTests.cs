using System.Security.Cryptography;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>Two outputs whose paths differ but lead to one folder are one place: neither replaces what the other delivered.</summary>
public class TwoPathsToOneFolderTests
{
    private const int Pairs = 5;

    private readonly ITestOutputHelper _output;

    public TwoPathsToOneFolderTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("move", true, true)]
    [InlineData("move", true, false)]
    [InlineData("move", false, false)]
    [InlineData("copy", true, true)]
    public async Task Every_original_that_goes_has_its_own_delivery(string mode, bool overwrite, bool otherFilesThere)
    {
        using var dir = new TempDirectory();
        string first = CreateFolder(dir, "first");
        string second = CreateFolder(dir, "second");
        string output = CreateFolder(dir, "out");
        string link = Path.Combine(dir.Path, "link");
        await LinkFactory.CreateDirectoryLinkAsync(link, output);
        var originals = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < Pairs; i++)
        {
            foreach (string folder in new[] { first, second })
            {
                string path = Path.Combine(folder, $"f{i}.txt");
                await File.WriteAllTextAsync(path, $"{Path.GetFileName(folder)} {i}");
                originals[path] = Sha256(path);
            }

            if (otherFilesThere)
            {
                await File.WriteAllTextAsync(Path.Combine(output, $"f{i}.txt"), $"earlier {i}");
            }
        }

        NodeDefinition firstIn = PipelineBuilder.Node("FolderInput", new { path = first });
        NodeDefinition secondIn = PipelineBuilder.Node("FolderInput", new { path = second });
        NodeDefinition direct = PipelineBuilder.Node("FolderOutput", new { path = output, mode, overwrite });
        NodeDefinition linked = PipelineBuilder.Node("FolderOutput", new { path = link, mode, overwrite });
        var graph = new PipelineGraph
        {
            Nodes = { firstIn, secondIn, direct, linked },
            Connections =
            {
                new Connection { FromNode = firstIn.Id, ToNode = direct.Id },
                new Connection { FromNode = secondIn.Id, ToNode = linked.Id },
            },
        };

        ExecutionResult result = await new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
            .RunAsync(graph);

        var delivered = Directory.GetFiles(output).Select(Sha256).ToHashSet(StringComparer.Ordinal);
        string[] gone = [.. originals.Keys.Where(path => !File.Exists(path))];
        string[] lost = [.. originals.Where(o => !delivered.Contains(o.Value)).Select(o => o.Key).Where(path => !File.Exists(path))];
        _output.WriteLine($"[two-outputs] mode={mode} overwrite={overwrite} other-files-there={otherFilesThere} originals={originals.Count} succeeded={result.Succeeded} failed={result.Failed} originals-gone={gone.Length} files-in-folder={delivered.Count} lost={lost.Length}");
        Array.ForEach(lost, path => _output.WriteLine($"lost: {Path.GetRelativePath(dir.Path, path)}"));
        lost.Should().BeEmpty("a deleted original must survive as a delivery");
        result.Jobs.Where(j => j.Status == FileJobStatus.Failed).Select(j => j.ErrorMessage).Should().BeEmpty();
        gone.Should().HaveCount(string.Equals(mode, "move", StringComparison.Ordinal) ? originals.Count : 0);
        delivered.Should().BeEquivalentTo(originals.Values, "each file keeps its own name in the folder");
    }

    /// <summary>The file the first output finds is claimed for both paths, so the second output steps aside.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task File_found_by_one_path_is_not_replaced_by_the_other(bool overwrite)
    {
        using var dir = new TempDirectory();
        string first = CreateFolder(dir, "first");
        string second = CreateFolder(dir, "second");
        string output = CreateFolder(dir, "out");
        string link = Path.Combine(dir.Path, "link");
        await LinkFactory.CreateDirectoryLinkAsync(link, output);
        await File.WriteAllTextAsync(Path.Combine(first, "f.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(second, "f.txt"), "second");
        await File.WriteAllTextAsync(Path.Combine(output, "f.txt"), "first");
        NodeDefinition firstIn = PipelineBuilder.Node("FolderInput", new { path = first });
        NodeDefinition secondIn = PipelineBuilder.Node("FolderInput", new { path = second });
        NodeDefinition direct = PipelineBuilder.Node("FolderOutput", new { path = output, mode = "move", overwrite });
        NodeDefinition linked = PipelineBuilder.Node("FolderOutput", new { path = link, mode = "move", overwrite });
        var graph = new PipelineGraph { Nodes = { firstIn, secondIn, direct, linked } };
        graph.Connections.Add(new Connection { FromNode = firstIn.Id, ToNode = direct.Id });
        graph.Connections.Add(new Connection { FromNode = secondIn.Id, ToNode = linked.Id });

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot);

        forecast.Contradictions().Should().BeEmpty();
        FileJob skipped = forecast.Live.Jobs.Should().ContainSingle(j => j.Status == FileJobStatus.Skipped).Subject;
        skipped.AlreadyThere.Should().BeTrue();
        skipped.OriginalPath.Should().Be(Path.Combine(first, "f.txt"));
        (await File.ReadAllTextAsync(Path.Combine(output, "f.txt"))).Should().Be("first");
        (await File.ReadAllTextAsync(Path.Combine(output, "f_1.txt"))).Should().Be("second");
        File.Exists(skipped.OriginalPath).Should().BeTrue("its result was only found");
        File.Exists(Path.Combine(second, "f.txt")).Should().BeFalse();
    }

    private static string CreateFolder(TempDirectory dir, string name) => Directory.CreateDirectory(Path.Combine(dir.Path, name)).FullName;

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
