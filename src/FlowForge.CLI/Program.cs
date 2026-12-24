using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlowForge.CLI;
using FlowForge.Core.DependencyInjection;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;

var rootCommand = new RootCommand("FlowForge — node-based file processing pipeline runner");

var pipelineArgument = new Argument<FileInfo>("pipeline")
{
    Description = "Path to the .ffpipe pipeline file"
};

var inputOption = new Option<DirectoryInfo?>("--input")
{
    Description = "Override the first FolderInput node's source folder"
};

var outputOption = new Option<DirectoryInfo?>("--output")
{
    Description = "Override the first FolderOutput node's destination folder"
};

var dryRunOption = new Option<bool>("--dry-run")
{
    Description = "Simulate the pipeline without writing any files"
};

var readDatesOption = new Option<bool>("--read-dates")
{
    Description = "With --dry-run: open each photo to read the date it was taken. Files that are only online are downloaded."
};

var verboseOption = new Option<bool>("--verbose")
{
    Description = "Print per-file log entries to stdout"
};

var formatOption = new Option<string>("--format")
{
    Description = "Output format: text (human-readable) or json (machine-readable)",
    DefaultValueFactory = _ => "text",
};
formatOption.AcceptOnlyFromAmong("text", "json");

var runCommand = new Command("run", "Execute a FlowForge pipeline");
runCommand.Arguments.Add(pipelineArgument);
runCommand.Options.Add(inputOption);
runCommand.Options.Add(outputOption);
runCommand.Options.Add(dryRunOption);
runCommand.Options.Add(readDatesOption);
runCommand.Options.Add(verboseOption);
runCommand.Options.Add(formatOption);

runCommand.Validators.Add(result =>
{
    if (result.GetValue(readDatesOption) && !result.GetValue(dryRunOption))
    {
        result.AddError("--read-dates works only with --dry-run; a run always reads the dates.");
    }
});

runCommand.SetAction(async (parseResult, cancellationToken) =>
{
    FileInfo pipelineFile = parseResult.GetValue(pipelineArgument)!;
    DirectoryInfo? inputDir = parseResult.GetValue(inputOption);
    DirectoryInfo? outputDir = parseResult.GetValue(outputOption);
    bool dryRun = parseResult.GetValue(dryRunOption);
    bool readDates = parseResult.GetValue(readDatesOption);
    bool verbose = parseResult.GetValue(verboseOption);
    string format = parseResult.GetValue(formatOption)!;

    try
    {
        return await RunPipelineAsync(pipelineFile, inputDir, outputDir, dryRun, readDates, verbose, format, cancellationToken).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
        // Left to the library, an unexpected error would exit with 1, which means "partial", under a stack trace.
        string hint = verbose ? string.Empty : " (--verbose shows the details)";
        Console.Error.WriteLine($"Unexpected error: {ex.Message.ReplaceLineEndings(" ")}{hint}");
        if (verbose)
        {
            Console.Error.WriteLine(ex);
        }

        return CliExitCode.Failure;
    }
});

rootCommand.Subcommands.Add(runCommand);

// Parse errors exit with Failure: the library's default error exit is 1, which means "partial".
ParseResult parseResult = rootCommand.Parse(args);
if (parseResult.Errors.Count > 0)
{
    foreach (ParseError error in parseResult.Errors)
    {
        Console.Error.WriteLine(error.Message);
    }

    return CliExitCode.Failure;
}

return await parseResult.InvokeAsync().ConfigureAwait(false);

static async Task<int> RunPipelineAsync(
    FileInfo pipelineFile,
    DirectoryInfo? inputDir,
    DirectoryInfo? outputDir,
    bool dryRun,
    bool readDates,
    bool verbose,
    string format,
    CancellationToken cancellationToken)
{
    bool jsonMode = format.Equals("json", StringComparison.OrdinalIgnoreCase);
    TextWriter statusWriter = jsonMode ? Console.Error : Console.Out;

    ConfigureLogging(verbose, jsonMode);

    var services = new ServiceCollection();
    services.AddLogging(builder => builder.AddSerilog(dispose: true));
    services.AddFlowForgeCore();
    ServiceProvider sp = services.BuildServiceProvider();

    // dispose: true on AddSerilog ensures Serilog flushes when the ServiceProvider is disposed
    await using ConfiguredAsyncDisposable spLifetime = sp.ConfigureAwait(false);

    // Resolve runner from DI container before the try block so that DI failures
    // are not caught by the InvalidOperationException handler below.
    PipelineRunner runner = sp.GetRequiredService<PipelineRunner>();

    try
    {
        if (!pipelineFile.Exists)
        {
            Console.Error.WriteLine($"Pipeline file not found: '{pipelineFile.FullName}'");
            return CliExitCode.Failure;
        }

        PipelineGraph? graph = await LoadAndConfigurePipelineAsync(
            pipelineFile, inputDir, outputDir, dryRun, statusWriter, cancellationToken).ConfigureAwait(false);

        if (graph is null)
        {
            return CliExitCode.Failure;
        }

        IProgress<PipelineProgressEvent> progress = new CliProgressReporter(statusWriter, Console.Error, verbose);

        ExecutionResult result = await runner.RunAsync(graph, dryRun, readDates, progress, cancellationToken).ConfigureAwait(false);

        PrintSummary(result, statusWriter, jsonMode);

        return CliExitCode.FromResult(result);
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("Pipeline execution was cancelled.");
        return CliExitCode.Failure;
    }
    catch (PipelineLoadException ex)
    {
        Console.Error.WriteLine($"Failed to load pipeline: {ex.Message}");
        return CliExitCode.Failure;
    }
    catch (FileNotFoundException ex)
    {
        Console.Error.WriteLine($"File not found: {ex.Message}");
        return CliExitCode.Failure;
    }
    catch (DirectoryNotFoundException ex)
    {
        Console.Error.WriteLine($"Directory not found: {ex.Message}");
        return CliExitCode.Failure;
    }
    catch (NodeConfigurationException ex)
    {
        Console.Error.WriteLine($"Configuration error: {ex.Message}");
        return CliExitCode.Failure;
    }
    catch (InvalidOperationException ex)
    {
        // Pipeline validation errors (e.g. missing connections, invalid config).
        // DI resolution failures won't reach here — GetRequiredService is called above the try block.
        Console.Error.WriteLine($"Pipeline error: {ex.Message}");
        return CliExitCode.Failure;
    }
}

// Configure Serilog — route to stderr in JSON mode to keep stdout clean for machine parsing.
static void ConfigureLogging(bool verbose, bool jsonMode)
{
    LogEventLevel minimumLevel = verbose ? LogEventLevel.Information : LogEventLevel.Warning;
    LoggerConfiguration logConfig = new LoggerConfiguration()
        .MinimumLevel.Is(minimumLevel);

    // A stack trace helps whoever asked for details; everyone else gets the line that says what went wrong.
    string outputTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}" + (verbose ? "{Exception}" : string.Empty);

    if (jsonMode)
    {
        logConfig.WriteTo.Console(
            outputTemplate: outputTemplate,
            formatProvider: CultureInfo.InvariantCulture,
            standardErrorFromLevel: LogEventLevel.Verbose);
    }
    else
    {
        logConfig.WriteTo.Console(
            outputTemplate: outputTemplate,
            formatProvider: CultureInfo.InvariantCulture);
    }

    Log.Logger = logConfig.CreateLogger();
}

// Load the pipeline graph and apply input/output/dry-run overrides.
// Returns the configured graph, or null when nothing may run: the file has load notices, or an
// override directory or target was not found.
static async Task<PipelineGraph?> LoadAndConfigurePipelineAsync(
    FileInfo pipelineFile,
    DirectoryInfo? inputDir,
    DirectoryInfo? outputDir,
    bool dryRun,
    TextWriter statusWriter,
    CancellationToken cancellationToken)
{
    string fullPath = pipelineFile.FullName;
    statusWriter.WriteLine($"Loading pipeline: {fullPath}");

    PipelineGraph graph = await PipelineSerializer.LoadAsync(fullPath, cancellationToken).ConfigureAwait(false);

    // A file from an older version would run with behaviour it was not written for: list the changes and run nothing.
    if (graph.LoadNotices.Count > 0)
    {
        foreach (CompatNotice notice in graph.LoadNotices)
        {
            Console.Error.WriteLine(notice.NodeId is null ? notice.Message : $"{notice.TypeKey} ({notice.NodeId}): {notice.Message}");
        }

        Console.Error.WriteLine(
            $"Open and re-save this pipeline in FlowForge, or set its \"version\" to \"{KnownVersions.Current}\" by hand after reviewing the changes above.");
        return null;
    }

    statusWriter.WriteLine($"Pipeline '{graph.Name}' loaded ({graph.Nodes.Count} nodes, {graph.Connections.Count} connections)");

    if (inputDir is not null)
    {
        if (!inputDir.Exists)
        {
            Console.Error.WriteLine($"Input directory not found: '{inputDir.FullName}'");
            return null;
        }

        if (!ApplyNodeOverride(graph, "FolderInput", "path", inputDir.FullName, "Input", statusWriter))
        {
            return null;
        }
    }

    if (outputDir is not null)
    {
        if (!outputDir.Exists)
        {
            Console.Error.WriteLine($"Output directory not found: '{outputDir.FullName}'");
            return null;
        }

        if (!ApplyNodeOverride(graph, "FolderOutput", "path", outputDir.FullName, "Output", statusWriter))
        {
            return null;
        }
    }

    if (dryRun)
    {
        statusWriter.WriteLine("Mode: DRY RUN (no files will be written)");
    }

    statusWriter.WriteLine();
    return graph;
}

// Find a node by type key and override a config value. Returns false if the node was not found.
static bool ApplyNodeOverride(
    PipelineGraph graph,
    string typeKey,
    string configKey,
    string value,
    string label,
    TextWriter statusWriter)
{
    NodeDefinition? node = graph.Nodes.FirstOrDefault(n =>
        n.TypeKey.Equals(typeKey, StringComparison.Ordinal));

    if (node is null)
    {
        Console.Error.WriteLine($"No {typeKey} node found in pipeline to override.");
        return false;
    }

    node.Config[configKey] = JsonSerializer.SerializeToElement(value);
    statusWriter.WriteLine($"{label} override: {value}");
    return true;
}

// Print the pipeline execution summary to the status writer.
static void PrintSummary(ExecutionResult result, TextWriter statusWriter, bool jsonMode)
{
    double filesPerSec = result.Duration.TotalSeconds > 0
        ? result.TotalFiles / result.Duration.TotalSeconds
        : 0;

    statusWriter.WriteLine();
    statusWriter.WriteLine("--- Pipeline Summary ---");
    statusWriter.WriteLine($"  Total files : {result.TotalFiles}");
    statusWriter.WriteLine($"  Succeeded   : {result.Succeeded}");
    statusWriter.WriteLine($"  Failed      : {result.Failed}");
    statusWriter.WriteLine($"  Skipped     : {result.Skipped}");
    statusWriter.WriteLine($"    {Program.AlreadyThereLabel}: {result.AlreadyThere}");
    if (result.WithoutDateTaken > 0)
    {
        statusWriter.WriteLine($"  Photos      : {result.WithoutDateTaken} without a date taken");
    }

    statusWriter.WriteLine($"  Duration    : {result.Duration.TotalMilliseconds:F0} ms");
    if (filesPerSec > 0)
    {
        statusWriter.WriteLine($"  Throughput  : {filesPerSec:F1} files/sec");
    }

    statusWriter.WriteLine($"  Dry run     : {result.IsDryRun}");
    if (result.IsDryRun)
    {
        int withBackup = result.Jobs.Count(j => j.PreviewClaim == ClaimKind.ReplaceWithBackup);
        int replaced = withBackup + result.Jobs.Count(j => j.PreviewClaim == ClaimKind.Replace);
        int compared = result.Jobs.Count(j => j.PreviewClaim is ClaimKind.MayReplace or ClaimKind.MayReplaceWithBackup);
        string more = compared > 0 ? $", up to {compared} more may be replaced" : string.Empty;
        statusWriter.WriteLine($"  {Program.ReplacedLabel}: {replaced} ({withBackup} with a backup){more}");
        statusWriter.WriteLine($"  {Program.OriginalsLabel}: {result.OriginalsToDelete} ({result.OriginalsUndecided} more {Program.UndecidedLabel})");
        if (result.DatesNotRead)
        {
            statusWriter.WriteLine($"  {Program.DatesNotReadNote}");
        }

        statusWriter.WriteLine($"  {Program.MarkedCountLabel}: {result.Jobs.Count(j => j.PreviewMarker is not null)}");
    }

    // JSON output: structured result to stdout for machine consumption
    if (jsonMode)
    {
        Console.WriteLine(JsonSerializer.Serialize(result, JsonOutputOptions));
    }
}

/// <summary>Partial class to hold cached static members for the top-level Program.</summary>
internal partial class Program
{
    /// <summary>Labels the dry-run summary's count of jobs whose preview may differ from the real run.</summary>
    internal const string MarkedCountLabel = "Checked at run or unresolved";

    /// <summary>Says in a dry run's summary that some names are not the real ones, and how to see those.</summary>
    internal const string DatesNotReadNote = "Some names use the file dates for now. With --read-dates, the dry run opens each photo for the date it was taken.";

    /// <summary>Labels the dry-run summary's count of originals the real run deletes.</summary>
    internal const string OriginalsLabel = "Originals to delete";

    /// <summary>Labels the dry-run summary's count of files the real run saves over an existing one.</summary>
    internal const string ReplacedLabel = "Files to replace";

    /// <summary>Follows the count of originals the real run may delete or keep.</summary>
    internal const string UndecidedLabel = "decided at run";

    /// <summary>Labels the summary's count of skipped files whose destination already held the same bytes.</summary>
    internal const string AlreadyThereLabel = "of them already there";

    private static readonly JsonSerializerOptions JsonOutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
