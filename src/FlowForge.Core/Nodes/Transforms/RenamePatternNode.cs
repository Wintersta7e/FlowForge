using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public class RenamePatternNode : ITransformNode
{
    private const string NothingSet = "Rename (Pattern): no rename pattern is set. Write one under Rename Pattern ('pattern' in the pipeline file), for example {name}_{counter:000}{ext}.";

    // A typed separator while a date or number is written; a character no format gives a meaning to.
    private const char TypedSeparator = '\uE000';

    // What a dry run calls a folder that is named after data it does not read.
    private const string UnknownFolder = "unknown";

    private readonly ILogger<RenamePatternNode> _logger;

    public RenamePatternNode(ILogger<RenamePatternNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "RenamePattern";

    public bool MakesFolders => HasFolders(_pattern);

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("pattern", ConfigFieldType.String, Label: "Rename Pattern", Required: true, Placeholder: "{name}_{counter:000}{ext}", Description: "Tokens: {name}, {ext}, {counter:000}, {date:yyyy-MM-dd}, {meta:KEY}. A / starts a folder."),
        new ConfigField("startIndex", ConfigFieldType.Int, Label: "Counter Start", DefaultValue: "1", Description: "Starting number for {counter} token"),
    };

    private string _pattern = string.Empty;
    private int _startIndex = 1;
    private int _counter;
    private bool _numbersFiles;

    /// <summary>Dry run only: true once a file was numbered that the real run may refuse, which shifts the numbers after it.</summary>
    private bool _numbersUnresolved;

    private static readonly Regex TokenRegex = new(
        @"\{(?<token>name|ext|counter|date|meta)(?::(?<format>[^}]+))?\}",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(5));

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (!config.TryGetValue("pattern", out JsonElement patternElement) ||
            patternElement.ValueKind == JsonValueKind.Null)
        {
            throw new NodeConfigurationException(NothingSet);
        }

        _pattern = patternElement.GetString()
            ?? throw new NodeConfigurationException(NothingSet);

        if (string.IsNullOrWhiteSpace(_pattern))
        {
            throw new NodeConfigurationException(NothingSet);
        }

        if (WhyRefused(_pattern) is { } reason)
        {
            throw new NodeConfigurationException($"Rename (Pattern): {reason}");
        }

        _pattern = OnTypedText(_pattern, text => NameRules.WithSeparator(text, Path.DirectorySeparatorChar), format => NameRules.WithSeparator(format, TypedSeparator));

        if (config.TryGetValue("startIndex", out JsonElement startIndexElement))
        {
            _startIndex = startIndexElement.GetInt32();
        }

        _counter = _startIndex - 1;

        _logger.LogDebug("RenamePattern: configured with Pattern={Pattern}, StartIndex={StartIndex}", _pattern, _startIndex);

        // Validate date format tokens eagerly so bad patterns fail at configure time
        MatchCollection tokens = TokenRegex.Matches(_pattern);
        _numbersFiles = tokens.Any(m => string.Equals(m.Groups["token"].Value, "counter", StringComparison.Ordinal));
        foreach (Match m in tokens)
        {
            if (string.Equals(m.Groups["token"].Value, "date", StringComparison.Ordinal) && !string.IsNullOrEmpty(m.Groups["format"].Value))
            {
                try
                {
                    DateTime.Today.ToString(m.Groups["format"].Value, CultureInfo.InvariantCulture);
                }
                catch (FormatException ex)
                {
                    throw new NodeConfigurationException(
                        $"Rename (Pattern): invalid date format '{m.Groups["format"].Value}': {ex.Message}", ex);
                }
            }
        }
    }

    /// <summary>Whether a pattern, as the user typed it, puts files into folders.</summary>
    internal static bool HasFolders(string pattern) => Outline(pattern).Contains('/', StringComparison.Ordinal);

    /// <summary>What is wrong with the folders in a pattern, in one sentence; null when nothing is.</summary>
    public static string? WhyRefused(string pattern)
    {
        string outline = Outline(pattern);
        if (outline.StartsWith('/'))
        {
            return "The pattern must not start with /. Folders are made inside the output folder.";
        }

        string[] parts = outline.Split('/');
        if (parts.Length == 1)
        {
            return null;
        }

        return Array.Find(parts, part => part is "." or "..") is { } dots
            ? $"A folder in the pattern cannot be named \"{dots}\". Folders are made inside the output folder."
            : Array.Exists(parts, part => NameRules.Trimmed(part).Length == 0)
                ? "A folder in the pattern has no name. Remove the extra / or write a name between them."
                : null;
    }

    /// <summary>The pattern with every typed separator as <c>/</c> and something that is none for all that is filled in.</summary>
    private static string Outline(string pattern)
    {
        string marked = OnTypedText(pattern, text => NameRules.WithSeparator(text, '/'), format => NameRules.WithSeparator(format, TypedSeparator));
        return TokenRegex.Replace(marked, match => match.Groups["format"].Value.Split(TypedSeparator) is { Length: > 1 } formats
            ? string.Join('/', formats.Select(format => format.Length == 0 ? format : "x"))
            : "x");
    }

    /// <summary>
    /// Changes what the user typed as text: all outside the tokens, and the formats of dates and numbers. A
    /// <c>{meta:KEY}</c> names a key, whatever is in it.
    /// </summary>
    private static string OnTypedText(string pattern, Func<string, string> outside, Func<string, string> inFormat)
    {
        var result = new StringBuilder();
        int end = 0;
        foreach (Match match in TokenRegex.Matches(pattern))
        {
            result.Append(outside(pattern[end..match.Index]));
            result.Append(string.Equals(match.Groups["token"].Value, "meta", StringComparison.Ordinal) ? match.Value : inFormat(match.Value));
            end = match.Index + match.Length;
        }

        return result.Append(outside(pattern[end..])).ToString();
    }

    public Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string oldName = job.FileName;
        string directory = job.DirectoryName;
        string nameWithoutExt = Path.GetFileNameWithoutExtension(job.CurrentPath);
        string extension = Path.GetExtension(job.CurrentPath);

        int currentCounter = Interlocked.Increment(ref _counter);

        bool unknownData = false;
        string newName = TokenRegex.Replace(_pattern, match =>
        {
            string token = match.Groups["token"].Value;
            string format = match.Groups["format"].Value;

            return token switch
            {
                "name" => nameWithoutExt,
                "ext" => extension,
                "counter" => string.IsNullOrEmpty(format)
                    ? currentCounter.ToString(CultureInfo.InvariantCulture)
                    : Formatted(currentCounter.ToString(format, CultureInfo.InvariantCulture)),
                "date" => ResolveDateToken(format),
                "meta" => ResolveMetaToken(job, format, context, ref unknownData),
                _ => match.Value
            };
        });

        if (context.DryRun && _numbersFiles)
        {
            MarkNumber(job, context);
        }

        if (unknownData)
        {
            string[] parts = newName.Split(Path.DirectorySeparatorChar);
            newName = string.Join(Path.DirectorySeparatorChar, parts.Select((part, i) => i < parts.Length - 1 && NameRules.Trimmed(part).Length == 0 ? UnknownFolder : part));
        }

        string newPath = NameRules.Check(directory, oldName, newName);

        // The rename is logical: only the name changes; the output resolves name clashes.
        job.CurrentPath = newPath;
        job.NodeLog.Add($"RenamePattern: '{oldName}' → '{Path.GetRelativePath(directory, newPath)}'");

        IEnumerable<FileJob> result = new[] { job };
        return Task.FromResult(result);
    }

    /// <summary>
    /// A file gets its number from how many came before it, so one the real run may refuse, or may let through after
    /// all, leaves the numbers after it unresolved.
    /// </summary>
    private void MarkNumber(FileJob job, RunContext context)
    {
        if (_numbersUnresolved || context.Destinations.MayMissJobs)
        {
            job.PreviewMarker = PreviewMarker.Unresolved;
        }

        _numbersUnresolved |= job.PreviewMarker is not null || job.MayFailAtRun;
    }

    /// <summary>
    /// A missing key resolves to an empty string. A dry run reads no file content, so a key missing there may
    /// exist in the real run: the job's preview is unresolved.
    /// </summary>
    private static string ResolveMetaToken(FileJob job, string format, RunContext context, ref bool unknown)
    {
        if (!string.IsNullOrEmpty(format) && job.Metadata.TryGetValue(format, out string? metaValue))
        {
            return NameRules.WithoutSeparators(metaValue);
        }

        if (context.DryRun)
        {
            job.PreviewMarker = PreviewMarker.Unresolved;
            unknown = true;
        }

        return string.Empty;
    }

    /// <summary>A date or number as part of a name: only a separator the user typed starts a folder, not one the format brings.</summary>
    private static string Formatted(string value) => NameRules.WithoutSeparators(value).Replace(TypedSeparator, Path.DirectorySeparatorChar);

    private static string ResolveDateToken(string? format)
    {
        try
        {
            return string.IsNullOrEmpty(format)
                ? DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : Formatted(DateTime.Today.ToString(format, CultureInfo.InvariantCulture));
        }
        catch (FormatException)
        {
            return DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
