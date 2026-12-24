using FlowForge.CLI;
using FlowForge.Core.Execution;
using FluentAssertions;

namespace FlowForge.Tests.Cli;

public class CliProgressReporterTests
{
    [Fact]
    public void Discovered_count_is_written_before_processing_starts()
    {
        using var status = new StringWriter();
        using var error = new StringWriter();
        var reporter = new CliProgressReporter(status, error, verbose: false);

        reporter.Report(new PhaseChanged(ExecutionPhase.Enumerating));
        reporter.Report(new FilesDiscovered(2));
        reporter.Report(new PhaseChanged(ExecutionPhase.Processing));

        string text = status.ToString();
        int scanned = text.IndexOf("Scanning... 2 files found", StringComparison.Ordinal);
        int processing = text.IndexOf("Processing 2 files...", StringComparison.Ordinal);
        scanned.Should().BeGreaterThanOrEqualTo(0, "the scan count must be written; status was '{0}'", text);
        processing.Should().BeGreaterThan(scanned, "processing must follow the scan count; status was '{0}'", text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Files_left_out_are_told_once_since_the_detailed_output_has_the_log(bool verbose)
    {
        using var status = new StringWriter();
        using var error = new StringWriter();
        var reporter = new CliProgressReporter(status, error, verbose);

        reporter.Report(new FilesDiscovered(0));
        reporter.Report(new FilesLeftOut(12));

        status.ToString().Contains("12 files in the output folder were left out.", StringComparison.Ordinal).Should().Be(!verbose);
    }
}
