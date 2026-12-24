using System.Reflection;
using FlowForge.CLI;
using FlowForge.Core.Execution;
using FlowForge.Tests.Helpers;
using FlowForge.UI;
using FluentAssertions;

namespace FlowForge.Tests.Docs;

/// <summary>What the documents say about data that leaves a computer, and who the programs say they belong to.</summary>
public class PrivacyClaimTests
{
    private const string TelemetrySwitch = "AVALONIA_TELEMETRY_OPTOUT";

    // Logs hold full paths, and reports are public.
    [Fact]
    public async Task Guide_warns_before_a_log_file_goes_into_a_report()
    {
        string[] lines = await File.ReadAllLinesAsync(RepoRoot.Combine("docs", "USER_GUIDE.md"));
        IEnumerable<string> section = lines.SkipWhile(line => !string.Equals(line, "## Logging", StringComparison.Ordinal))
            .Skip(1).TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal));

        section.Should().Contain(line => line.Contains("names and folders of your files", StringComparison.Ordinal)
            && line.Contains("before you attach", StringComparison.Ordinal));
    }

    // The package that reports is there only while Avalonia brings it.
    [Fact]
    public async Task Build_reports_are_documented_and_off_in_our_own_builds()
    {
        string assets = await File.ReadAllTextAsync(RepoRoot.Combine("src", "FlowForge.UI", "obj", "project.assets.json"));
        bool reports = assets.Contains("\"Avalonia.BuildServices/", StringComparison.Ordinal);

        string readme = await File.ReadAllTextAsync(RepoRoot.Combine("README.md"));
        readme.Contains($"`{TelemetrySwitch}=1`", StringComparison.Ordinal).Should().Be(reports);
        foreach (string workflow in Directory.GetFiles(RepoRoot.Combine(".github", "workflows"), "*.yml"))
        {
            (await File.ReadAllLinesAsync(workflow)).Contains($"  {TelemetrySwitch}: 1", StringComparer.Ordinal).Should().Be(reports, "of {0}", workflow);
        }
    }

    [Fact]
    public async Task Programs_name_the_holder_the_licence_names()
    {
        const string start = "Copyright (c) ";
        string notice = (await File.ReadAllLinesAsync(RepoRoot.Combine("LICENSE"))).Single(line => line.StartsWith(start, StringComparison.Ordinal));
        string holder = notice[start.Length..].Split(' ', 2)[1];

        foreach (Assembly assembly in new[] { typeof(PipelineRunner).Assembly, typeof(CliExitCode).Assembly, typeof(App).Assembly })
        {
            assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright.Should().Be(notice);
            assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company.Should().Be(holder);
            assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product.Should().Be("FlowForge");
        }
    }
}
