using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public class RenamePatternNode : ITransformNode
{
    private const string NothingSet = "Rename (Pattern): no rename pattern is set. Write one under Rename Pattern ('pattern' in the pipeline file), for example {name}_{counter:000}{ext}.";

    // A typed separator while a date or number is written; a character no format gives a meaning to.
    private const char TypedSeparator = '\uE000';

    private const string KnownParts = "{name}, {ext}, {counter}, {taken}, {modified}, {parent}, {date} and {meta:KEY}";

    private const string UseModified = "modified";
    private const string Fail = "fail";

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
        new ConfigField("pattern", ConfigFieldType.String, Label: "Rename Pattern", Required: true, Placeholder: "{name}_{counter:000}{ext}", Description: "{name}, {ext}, {counter:000}, {taken:yyyy-MM-dd}, {modified:yyyy-MM-dd}, {parent}, {date:yyyy-MM-dd} (today), {meta:KEY}. A / starts a folder."),
        new ConfigField("startIndex", ConfigFieldType.Int, Label: "Counter Start", DefaultValue: "1", Description: "Starting number for {counter} token"),
        new ConfigField("dateTakenFallback", ConfigFieldType.Select, Label: "Photos without a date taken", DefaultValue: UseModified, Options: new[] { UseModified, Fail }, Description: "modified: use the day the file was last changed. fail: leave the photo where it is and say so."),
    };

    private string _pattern = string.Empty;
    private int _startIndex = 1;
    private int _counter;
    private bool _numbersFiles;
    private bool _namesByDateTaken;
    private bool _failsWithoutDateTaken;

    /// <summary>Dry run only: true once a file was numbered that the real run may refuse, which shifts the numbers after it.</summary>
    private bool _numbersUnresolved;

    private static readonly Regex TokenRegex = new(
        @"\{(?:(?<token>name|ext|parent)|(?<token>counter|date|modified|taken)(?::(?<format>[^}]+))?|(?<token>meta):(?<format>[^}]+))\}",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(5));

    private static readonly Regex InBraces = new(@"\{[^{}]*\}", RegexOptions.Compiled, TimeSpan.FromSeconds(5));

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

        string fallback = SettingValue.Of(config, "dateTakenFallback") ?? UseModified;
        _failsWithoutDateTaken = fallback.Equals(Fail, StringComparison.OrdinalIgnoreCase);
        if (!_failsWithoutDateTaken && !fallback.Equals(UseModified, StringComparison.OrdinalIgnoreCase))
        {
            throw new NodeConfigurationException($"Rename (Pattern): 'dateTakenFallback' cannot be '{fallback}'. It must be '{UseModified}' or '{Fail}'.");
        }

        _counter = _startIndex - 1;

        _logger.LogDebug("RenamePattern: configured with Pattern={Pattern}, StartIndex={StartIndex}", _pattern, _startIndex);

        _numbersFiles = TokenRegex.Matches(_pattern).Any(m => m.Groups["token"].Value is "counter");
        _namesByDateTaken = TokenRegex.Matches(_pattern).Any(m => m.Groups["token"].Value is "taken");
    }

    /// <summary>Whether a pattern, as the user typed it, puts files into folders.</summary>
    internal static bool HasFolders(string pattern) => Outline(pattern).Contains('/', StringComparison.Ordinal);

    /// <summary>Whether a pattern that is refused now ran before, with the refused part written into the name or left out.</summary>
    internal static bool RefusesWhatRan(string pattern) =>
        WhyPartRefused(pattern) is not null && Regex.Matches(pattern, @"\{(?<token>counter|date):(?<format>[^}]+)\}", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(5))
            .All(match => Text(match, format => DateTime.UnixEpoch.ToString(format, CultureInfo.InvariantCulture)) is not null);

    /// <summary>Whether a pattern fills in text that can hold a character Windows does not take in a name, which is now written as <c>_</c>.</summary>
    internal static bool CleansValues(string pattern) =>
        WhyPartRefused(pattern) is null && TokenRegex.Matches(pattern).Any(match => match.Groups["token"].Value is "meta"
            ? !match.Groups["format"].Value.StartsWith("File:", StringComparison.OrdinalIgnoreCase)
            : match.Groups["format"].Value is { Length: > 0 } && Text(match, format => NameRules.DateText(DateTime.UnixEpoch, format)) is { } text && NameRules.CheckCharacters(text) is not null);

    /// <summary>Whether a date in the pattern is one letter, which .NET takes for a whole date or time of its own form.</summary>
    internal static bool HasOneLetterDate(string pattern) =>
        WhyPartRefused(pattern) is null && TokenRegex.Matches(pattern).Any(match => match.Groups["token"].Value is "date" && match.Groups["format"].Value is "y" or "M" or "d");

    /// <summary>What is wrong with a pattern, in one sentence; null when nothing is.</summary>
    public static string? WhyRefused(string pattern) => WhyPartRefused(pattern) ?? WhyFoldersRefused(pattern);

    /// <summary>What a date or number format makes of an example, with its separators as text; null when .NET cannot read it.</summary>
    private static string? Text(Match token, Func<string, string> writeDate, int number = 1)
    {
        string format = token.Groups["format"].Value;
        try
        {
            return token.Groups["token"].Value is "counter" ? number.ToString(format, CultureInfo.InvariantCulture) : writeDate(format);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The first name part, format or character in a pattern that no name can be made of, in one sentence.</summary>
    private static string? WhyPartRefused(string pattern)
    {
        var typed = new List<string>();
        OnTypedText(
            pattern,
            text =>
            {
                typed.Add(text);
                return text;
            },
            format => format);
        if (typed.Select(text => InBraces.Match(text)).FirstOrDefault(match => match.Success) is { } unknown)
        {
            return $"There is no {unknown.Value}. You can use {KnownParts}.";
        }

        if (typed.Exists(text => text.AsSpan().ContainsAny('{', '}')))
        {
            return "The { and } in the pattern do not fit together. Write each name part like {name}.";
        }

        return TokenRegex.Matches(pattern).Select(WhyFormatRefused).FirstOrDefault(reason => reason is not null)
            ?? typed.Select(NameRules.CheckCharacters).FirstOrDefault(reason => reason is not null);
    }

    private static string? WhyFormatRefused(Match token) => (token.Groups["token"].Value, token.Groups["format"].Value) switch
    {
        ("date", { Length: > 0 } format) => NameRules.CheckDateFormat(format)
            ?? (NameRules.HasTime(format) ? "{date} is the day of the run and has no time. Use {modified} or {taken} for a time." : null),
        ("modified" or "taken", { Length: > 0 } format) => NameRules.CheckDateFormat(format),

        // A format without a digit gives every file the same name.
        ("counter", { Length: > 0 } format) when Text(token, _ => string.Empty) is not { } one || string.Equals(one, Text(token, _ => string.Empty, number: 2), StringComparison.Ordinal) =>
            $"\"{format}\" is not a way to write a number. Write one 0 for each digit, such as {{counter:000}}.",
        _ => null,
    };

    private static string? WhyFoldersRefused(string pattern)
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

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string oldName = job.FileName;
        string originalFolder = Path.GetFileName(Path.GetDirectoryName(job.OriginalPath)) ?? string.Empty;
        string directory = job.DirectoryName;
        string nameWithoutExt = Path.GetFileNameWithoutExtension(job.CurrentPath);
        string extension = Path.GetExtension(job.CurrentPath);

        DateTime taken = _namesByDateTaken ? await DateTakenAsync(job, context, ct).ConfigureAwait(false) : default;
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
                "date" => DateValue(DateTime.Today, format),
                "modified" => DateValue(ModifiedOf(job), format),
                "taken" => DateValue(taken, format),
                "parent" => originalFolder,
                "meta" => ResolveMetaToken(job, format, context, ref unknownData),
                _ => match.Value
            };
        });

        if (context.DryRun && _numbersFiles)
        {
            MarkNumber(job, context);
        }

        newName = CheckNotEmpty(job, newName, unknownData);
        string newPath = NameRules.Check(job, directory, oldName, newName);

        // The rename is logical: only the name changes; the output resolves name clashes.
        job.CurrentPath = newPath;
        job.NodeLog.Add($"RenamePattern: '{oldName}' → '{Path.GetRelativePath(directory, newPath)}'");

        return [job];
    }

    /// <summary>
    /// When the photo was taken; without such a date the one its file was last changed, unless the user wants it left alone.
    /// A plain dry run opens no file, so it takes the date of the file for now.
    /// </summary>
    private async Task<DateTime> DateTakenAsync(FileJob job, RunContext context, CancellationToken ct)
    {
        if (!context.ReadDates)
        {
            context.DatesNotRead = true;
            job.PreviewMarker = PreviewMarker.Unresolved;
            job.NameIsGuess = true;
            job.MayFailAtRun |= _failsWithoutDateTaken;
            job.NodeLog.Add("RenamePattern: The date taken was not read; the name uses the file's modified date for now [dry-run]");
            return ModifiedOf(job);
        }

        PhotoDate date = await context.DateTakenAsync(job, ct).ConfigureAwait(false);
        if (date.Taken is { } taken)
        {
            return taken;
        }

        context.CountWithoutDateTaken(job);
        if (_failsWithoutDateTaken)
        {
            throw new InvalidOperationException(date.Unreadable ? "The date this photo was taken could not be read." : "This photo has no date taken.");
        }

        job.NodeLog.Add($"RenamePattern: {(date.Unreadable ? "The date taken could not be read" : "No date taken")}; used the file's modified date.");
        return ModifiedOf(job);
    }

    /// <summary>
    /// A name that is only an ending, such as <c>.jpg</c>, lost what told the file from others, unless the original has no
    /// more either. In a dry run that did not read the data for the name, such a name or an empty folder is a guess.
    /// </summary>
    private static string CheckNotEmpty(FileJob job, string newName, bool unknownData)
    {
        string[] parts = newName.Split(Path.DirectorySeparatorChar);
        string last = NameRules.Trimmed(parts[^1]);
        bool onlyEnding = last.Length > 0 && IsOnlyEnding(last) && !IsOnlyEnding(Path.GetFileName(job.OriginalPath));
        if (!unknownData)
        {
            return onlyEnding ? throw new InvalidOperationException($"The new name is only an ending, \"{last.TrimStart()}\".") : newName;
        }

        for (int i = 0; i < parts.Length; i++)
        {
            bool isLast = i == parts.Length - 1;
            if (NameRules.Trimmed(parts[i]).Length == 0 || (isLast && onlyEnding))
            {
                parts[i] = isLast ? NameRules.Unknown + last.TrimStart() : NameRules.Unknown;
                job.MayFailAtRun = true;
            }
        }

        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    private static bool IsOnlyEnding(string name) => string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name));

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
        if (job.Metadata.TryGetValue(format, out string? metaValue))
        {
            return NameRules.CleanValue(metaValue);
        }

        if (context.DryRun)
        {
            job.PreviewMarker = PreviewMarker.Unresolved;
            unknown = true;
        }
        else
        {
            job.NodeLog.Add($"RenamePattern: there is no value for {{meta:{format}}}; it was left out");
        }

        return string.Empty;
    }

    /// <summary>A date or number as part of a name: only a separator the user typed starts a folder, not one the format brings.</summary>
    private static string Formatted(string value) => NameRules.CleanValue(value).Replace(TypedSeparator, Path.DirectorySeparatorChar);

    private static string DateValue(DateTime date, string format) => Formatted(NameRules.DateText(date, format.Length == 0 ? "yyyy-MM-dd" : format));

    /// <summary>The day on the user's own calendar.</summary>
    private static DateTime ModifiedOf(FileJob job) =>
        OriginalDates.ModifiedUtc(job)?.ToLocalTime() ?? throw new FileNotFoundException($"'{job.OriginalPath}' is no longer there.", job.OriginalPath);
}
