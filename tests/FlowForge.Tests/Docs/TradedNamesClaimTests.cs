using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Docs;

/// <summary>
/// When files of a run trade names, each is kept under a second name until all are saved, and a dry run says so in
/// their node logs. The user guide must quote that line as the runner writes it.
/// </summary>
public class TradedNamesClaimTests
{
    private const string GuidePath = "docs/USER_GUIDE.md";

    private readonly ITestOutputHelper _output;

    public TradedNamesClaimTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Guide_quotes_the_dry_run_line_about_traded_names()
    {
        using var dir = new TempDirectory();
        string data = Path.Combine(dir.Path, "data");
        Directory.CreateDirectory(data);
        string replaced = Path.Combine(data, "002.txt");
        await File.WriteAllTextAsync(replaced, "TWO");
        await File.WriteAllTextAsync(Path.Combine(data, "001.txt"), "ONE, another size than the file it lands on");
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = data })
            .AddTransform("Sort", new { field = "filename", direction = "desc" })
            .AddTransform("RenamePattern", new { pattern = "{counter:000}{ext}" })
            .AddOutput("FolderOutput", new { path = data, overwrite = true })
            .Build();

        ExecutionResult result = await new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
            .RunAsync(graph, dryRun: true);

        // The two files trade names, so the line sits on the job that reads 002.txt and quotes its path.
        var mismatches = new List<string>();
        string quoted = $"'{replaced}'";
        FileJob reader = result.Jobs.Single(j => string.Equals(j.OriginalPath, replaced, StringComparison.Ordinal));
        string[] lines = reader.NodeLog.Where(line => line.Contains(quoted, StringComparison.Ordinal)).ToArray();
        if (lines.Length != 1)
        {
            mismatches.Add($"dry run: {lines.Length} node-log lines quote {quoted}, expected the one about its second name: {string.Join(" | ", reader.NodeLog)}");
            ClaimCheck.Report(_output, "traded-names", 0, 1, mismatches);
            return;
        }

        string line = lines[0].Replace(quoted, "'…'", StringComparison.Ordinal);
        string text = File.ReadAllText(RepoRoot.Combine("docs", "USER_GUIDE.md"));
        if (!text.Contains($"`{line}`", StringComparison.Ordinal))
        {
            mismatches.Add($"{GuidePath}:1: does not quote the dry run's line about traded names `{line}`");
        }

        ClaimCheck.Report(_output, "traded-names", 1, 1, mismatches);
    }
}
