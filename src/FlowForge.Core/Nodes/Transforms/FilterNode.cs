using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public class FilterNode : ITransformNode
{
    private const string ConditionExample = """{"field":"size","operator":"greaterthan","value":"10MB"}""";
    private const string ConditionsMissing = $"Filter: there are no conditions. Add one under Conditions; in the pipeline file, 'conditions' is a list such as [{ConditionExample}].";
    private const string All = "all";
    private const string Any = "any";

    private static readonly string[] Matches = [All, Any, "none"];

    private static readonly string[] TextOperators = ["equals", "notequals", "contains", "startswith", "endswith", "matches"];

    private static readonly string[] OrderOperators = ["greaterthan", "lessthan"];

    private static readonly (string Suffix, long Bytes)[] SizeUnits = [("KB", 1L << 10), ("MB", 1L << 20), ("GB", 1L << 30)];

    // 'K' reads "Z", an offset such as "+02:00", or nothing; a trailing ".F" part may be left out.
    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd HH:mmK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK",
    ];

    private readonly ILogger<FilterNode> _logger;

    public FilterNode(ILogger<FilterNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "Filter";

    /// <summary>Everything a condition can look at, each with the comparisons to offer for it.</summary>
    public static IReadOnlyList<FilterField> Fields { get; } =
    [
        new("extension", TextOperators, ".jpg"),
        new("filename", TextOperators, "holiday"),
        new("size", OrderOperators, "10MB"),
        new("createdAt", OrderOperators, "2026-05-01"),
        new("modifiedAt", OrderOperators, "2026-05-01"),
    ];

    /// <summary>Every comparison there is.</summary>
    public static IReadOnlyList<string> Operators { get; } =
        ["equals", "notequals", "contains", "startswith", "endswith", "greaterthan", "lessthan", "matches"];

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("match", ConfigFieldType.Select, Label: "How many must be true", DefaultValue: All, Options: Matches,
            Description: "all: keep a file when every condition is true, any: when at least one is, none: when not a single one is"),
        new ConfigField("conditions", ConfigFieldType.Conditions, Label: "Conditions", Required: true,
            Placeholder: "[{\"field\":\"extension\",\"operator\":\"equals\",\"value\":\".jpg\"}]",
            Description: "What to look at, how to compare it, and with what. In the pipeline file this is a list. Fields: extension, filename, size, createdAt, modifiedAt. Operators: equals, notequals, contains, startswith, endswith, matches; for sizes and dates greaterthan and lessthan. A size is a number of bytes or a number with KB, MB or GB (10MB), and a date is written 2026-05-01 or 2026-05-01T14:30. For dates, greaterthan means at or after"),
    };

    private List<FilterCondition> _conditions = new();
    private string _match = All;

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (!TryReadConditions(config, out JsonElement conditions))
        {
            throw new NodeConfigurationException(ConditionsMissing);
        }

        _match = MatchOf(config) ?? throw new NodeConfigurationException(
            $"Filter: '{SettingValue.Of(config, "match")}' is not on the list. Pick {ImageFormats.OneOf(Matches)} under How many must be true ('match' in the pipeline file).");
        if (NeedsCondition(config))
        {
            throw new NodeConfigurationException($"Filter: \"{_match}\" needs something under 'conditions'. Add a condition, or choose \"all\".");
        }

        _conditions = new List<FilterCondition>();
        foreach (JsonElement element in conditions.EnumerateArray())
        {
            FilterFinding finding = Read(element, out FilterCondition condition, out ArgumentException? badPattern);
            if (finding != FilterFinding.None)
            {
                throw new NodeConfigurationException($"Filter: {WhyRefused(finding, condition, _conditions.Count + 1, badPattern)}", badPattern!);
            }

            _conditions.Add(condition with { Field = condition.Field.ToLowerInvariant(), Operator = condition.Operator.ToLowerInvariant() });
        }
    }

    /// <summary>The list of conditions, also from a file of an older build, which saved its text box as text. False when there is none.</summary>
    public static bool TryReadConditions(IDictionary<string, JsonElement> config, out JsonElement conditions)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.TryGetValue("conditions", out conditions) && TryGetArray(conditions, out conditions);
    }

    /// <summary>True when there is no condition and "any" or "none" is chosen: nothing could be said to be true or not.</summary>
    public static bool NeedsCondition(IDictionary<string, JsonElement> config) =>
        MatchOf(config) is not (null or All) && !(TryReadConditions(config, out JsonElement conditions) && conditions.GetArrayLength() > 0);

    /// <summary>What a run would say about one condition, and one thing it would not: an ending written without its dot.</summary>
    public static FilterFinding Check(JsonElement condition)
    {
        FilterFinding finding = Read(condition, out FilterCondition read, out _);
        return finding == FilterFinding.None && Is(read.Field, "extension") && (Is(read.Operator, "equals") || Is(read.Operator, "notequals")) && !read.Value.StartsWith('.')
            ? FilterFinding.EndingWithoutDot
            : finding;
    }

    /// <summary>
    /// True for conditions that ran before sizes and dates were read as such, and that this version refuses or may
    /// answer differently: an unknown field or operator, a size that is not a whole number, and any date order.
    /// </summary>
    internal static bool ReadsDifferentlyThanText(IDictionary<string, JsonElement> config)
    {
        if (!config.TryGetValue("conditions", out JsonElement conditions) || conditions.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        bool differs = false;
        foreach (JsonElement condition in conditions.EnumerateArray())
        {
            if (!TryReadPart(condition, "field", out string field)
                || !TryReadPart(condition, "operator", out string op)
                || !TryReadPart(condition, "value", out string value))
            {
                return false;
            }

            bool orders = Is(op, "greaterthan") || Is(op, "lessthan");
            differs |= !IsKnownField(field)
                || !Operators.Contains(op, StringComparer.OrdinalIgnoreCase)
                || (orders && IsDate(field))
                || (orders && Is(field, "size") && !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _));
        }

        return differs;
    }

    public Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        bool matches;
        try
        {
            // Each file is asked once for all conditions.
            FileInfo? content = _conditions.Exists(condition => condition.Field is "size") ? GetContentInfo(job, context) : null;
            FileInfo? original = _conditions.Exists(condition => IsDate(condition.Field)) ? GetFileInfo(job.OriginalPath) : null;

            bool Holds(FilterCondition condition) => EvaluateCondition(condition, job, IsDate(condition.Field) ? original : content);
            matches = _match switch
            {
                All => _conditions.TrueForAll(Holds),
                Any => _conditions.Exists(Holds),
                _ => !_conditions.Exists(Holds),
            };
        }
        catch (RegexMatchTimeoutException)
        {
            job.Status = FileJobStatus.Failed;
            job.ErrorMessage = "Filter: regex match timed out — possible ReDoS pattern.";
            job.NodeLog.Add(job.ErrorMessage);
            return Task.FromResult(Enumerable.Empty<FileJob>());
        }

        if (matches)
        {
            job.NodeLog.Add("Filter: passed");
            IEnumerable<FileJob> result = new[] { job };
            return Task.FromResult(result);
        }

        job.NodeLog.Add("Filter: dropped");
        job.Status = FileJobStatus.Skipped;
        return Task.FromResult(Enumerable.Empty<FileJob>());
    }

    /// <summary>The array itself, or the array a text value holds: older builds of the app saved their text box as text.</summary>
    private static bool TryGetArray(JsonElement element, out JsonElement array)
    {
        array = element;
        if (element.ValueKind == JsonValueKind.String)
        {
            try
            {
                array = JsonSerializer.Deserialize<JsonElement>(element.GetString()!);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        return array.ValueKind == JsonValueKind.Array;
    }

    private static bool TryReadPart(JsonElement condition, string part, out string text)
    {
        text = condition.ValueKind == JsonValueKind.Object
            && condition.TryGetProperty(part, out JsonElement element)
            && element.ValueKind == JsonValueKind.String
                ? element.GetString()!
                : null!;
        return text is not null;
    }

    // The option that is set, as it is listed; null for something that is not on the list.
    private static string? MatchOf(IDictionary<string, JsonElement> config) =>
        SettingValue.Of(config, "match") is { } match ? Array.Find(Matches, option => Is(option, match)) : All;

    /// <summary>Reads one condition as a run needs it, its size, date or pattern read once. The first thing wrong with it is the finding.</summary>
    private static FilterFinding Read(JsonElement element, out FilterCondition condition, out ArgumentException? badPattern)
    {
        badPattern = null;
        bool hasField = TryReadPart(element, "field", out string field);
        bool hasOperator = TryReadPart(element, "operator", out string op);
        bool hasValue = TryReadPart(element, "value", out string value);
        condition = new FilterCondition(field, op, value, 0, default, null);
        if (!hasField || !hasOperator || !hasValue)
        {
            return !hasField ? FilterFinding.FieldMissing : !hasOperator ? FilterFinding.OperatorMissing : FilterFinding.ValueMissing;
        }

        if (!IsKnownField(field))
        {
            return FilterFinding.FieldUnknown;
        }

        if (!Operators.Contains(op, StringComparer.OrdinalIgnoreCase))
        {
            return FilterFinding.OperatorUnknown;
        }

        if (Is(op, "matches"))
        {
            try
            {
                condition = condition with { Pattern = new Regex(value, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(2)) };
            }
            catch (ArgumentException ex)
            {
                badPattern = ex;
                return FilterFinding.NotAPattern;
            }
        }

        return OrderOperators.Contains(op, StringComparer.OrdinalIgnoreCase) ? ReadOrder(ref condition) : FilterFinding.None;
    }

    private static FilterFinding ReadOrder(ref FilterCondition condition)
    {
        if (Is(condition.Field, "size"))
        {
            bool isSize = TryReadBytes(condition.Value, out decimal bytes);
            condition = condition with { Bytes = bytes };
            return isSize ? FilterFinding.None : FilterFinding.NotASize;
        }

        if (IsDate(condition.Field))
        {
            bool isDate = TryReadMoment(condition.Value, out DateTime moment);
            condition = condition with { Moment = moment };
            return isDate ? FilterFinding.None : FilterFinding.NotADate;
        }

        return FilterFinding.None;
    }

    private static string WhyRefused(FilterFinding finding, FilterCondition condition, int number, ArgumentException? badPattern) => finding switch
    {
        FilterFinding.FieldMissing => PartMissing("field", number),
        FilterFinding.OperatorMissing => PartMissing("operator", number),
        FilterFinding.ValueMissing => PartMissing("value", number),
        FilterFinding.FieldUnknown =>
            $"condition {number} has the unknown field '{condition.Field}'. Fields: {string.Join(", ", Fields.Select(field => field.Key))}; for example {ConditionExample}.",
        FilterFinding.OperatorUnknown =>
            $"condition {number} has the unknown operator '{condition.Operator}'. Operators: {string.Join(", ", Operators)}; for example {ConditionExample}.",
        FilterFinding.NotASize =>
            $"condition {number} compares size with '{condition.Value}', which is not a size. Write a number of bytes, or a number with KB, MB or GB; for example 10MB or 1.5GB.",
        FilterFinding.NotADate =>
            $"condition {number} compares {condition.Field} with '{condition.Value}', which is not a date it can read. Write year-month-day, with a time if you need one; for example 2026-05-01 or 2026-05-01T14:30.",
        FilterFinding.NotAPattern => $"Invalid regex pattern '{condition.Value}': {badPattern?.Message}",
        _ => throw new UnreachableException($"'{finding}' does not stop a run."),
    };

    private static string PartMissing(string part, int number) =>
        $"condition {number} has no '{part}' written as text. Each condition needs 'field', 'operator' and 'value', for example {ConditionExample}.";

    private static bool IsKnownField(string field) => Fields.Any(known => Is(known.Key, field));

    private static bool Is(string text, string name) => string.Equals(text, name, StringComparison.OrdinalIgnoreCase);

    private static bool IsDate(string field) => Is(field, "createdAt") || Is(field, "modifiedAt");

    /// <summary>Reads "1000", "10MB" or "1.5 gb"; 1 KB is 1,024 bytes.</summary>
    private static bool TryReadBytes(string value, out decimal bytes)
    {
        string number = value.Trim();
        long unit = 1;
        foreach ((string suffix, long size) in SizeUnits)
        {
            if (number.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                number = number[..^suffix.Length].TrimEnd();
                unit = size;
                break;
            }
        }

        // No file is larger than long.MaxValue, and the limit keeps the multiplication in range.
        bytes = 0;
        if (!decimal.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount)
            || Math.Abs(amount) > long.MaxValue)
        {
            return false;
        }

        bytes = amount * unit;
        return true;
    }

    /// <summary>Reads an ISO date, with or without a time; one without an offset is UTC.</summary>
    private static bool TryReadMoment(string value, out DateTime moment) =>
        DateTime.TryParseExact(
            value.Trim(),
            DateFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out moment);

    private static bool EvaluateCondition(FilterCondition condition, FileJob job, FileInfo? fileInfo)
    {
        string fieldValue = GetFieldValue(condition.Field, job, fileInfo);

        // Operator is already lowercased at configure time (M5)
        return condition.Operator switch
        {
            "equals" => fieldValue.Equals(condition.Value, StringComparison.OrdinalIgnoreCase),
            "notequals" => !fieldValue.Equals(condition.Value, StringComparison.OrdinalIgnoreCase),
            "contains" => fieldValue.Contains(condition.Value, StringComparison.OrdinalIgnoreCase),
            "startswith" => fieldValue.StartsWith(condition.Value, StringComparison.OrdinalIgnoreCase),
            "endswith" => fieldValue.EndsWith(condition.Value, StringComparison.OrdinalIgnoreCase),
            // A date alone is its day's first moment, which belongs to "from" that day.
            "greaterthan" => Compare(condition, fieldValue, fileInfo) is int order && (IsDate(condition.Field) ? order >= 0 : order > 0),
            "lessthan" => Compare(condition, fieldValue, fileInfo) < 0,
            "matches" => condition.Pattern!.IsMatch(fieldValue),
            _ => throw new UnreachableException($"Configure accepted the unknown operator '{condition.Operator}'.")
        };
    }

    // Field is already lowercased at configure time (M5)
    private static string GetFieldValue(string field, FileJob job, FileInfo? fileInfo)
    {
        return field switch
        {
            "extension" => job.Extension,
            "filename" => job.FileName,
            "size" => GetFileSize(fileInfo),
            "createdat" => GetFileCreatedAt(fileInfo),
            "modifiedat" => GetFileModifiedAt(fileInfo),
            _ => throw new UnreachableException($"Configure accepted the unknown field '{field}'.")
        };
    }

    // The size is that of the bytes as they are now.
    private FileInfo? GetContentInfo(FileJob job, RunContext context)
    {
        // In a dry run a marked job's content was not rewritten, so its size is not the real run's.
        if (context.DryRun && job.PreviewMarker is not null)
        {
            job.PreviewMarker = PreviewMarker.Unresolved;
        }

        return GetFileInfo(job.ContentPath);
    }

    // Dates are asked of the original: a copy an image step made is new, and Linux cannot give it an older creation date.
    private FileInfo? GetFileInfo(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            _logger.LogWarning("Filter: file not found at '{FilePath}', using defaults", path);
            return null;
        }

        return info;
    }

    private static string GetFileSize(FileInfo? info)
    {
        return info?.Length.ToString(CultureInfo.InvariantCulture) ?? "0";
    }

    private static string GetFileCreatedAt(FileInfo? info)
    {
        return info != null
            ? info.CreationTimeUtc.ToString("o", CultureInfo.InvariantCulture)
            : DateTime.MinValue.ToString("o", CultureInfo.InvariantCulture);
    }

    private static string GetFileModifiedAt(FileInfo? info)
    {
        return info != null
            ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture)
            : DateTime.MinValue.ToString("o", CultureInfo.InvariantCulture);
    }

    private static int Compare(FilterCondition condition, string fieldValue, FileInfo? fileInfo) => condition.Field switch
    {
        "size" => decimal.Compare(fileInfo?.Length ?? 0, condition.Bytes),
        "createdat" => DateTime.Compare(fileInfo?.CreationTimeUtc ?? DateTime.MinValue, condition.Moment),
        "modifiedat" => DateTime.Compare(fileInfo?.LastWriteTimeUtc ?? DateTime.MinValue, condition.Moment),
        _ => CompareNumeric(fieldValue, condition.Value),
    };

    private static int CompareNumeric(string a, string b)
    {
        if (long.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out long numA) &&
            long.TryParse(b, NumberStyles.Integer, CultureInfo.InvariantCulture, out long numB))
        {
            return numA.CompareTo(numB);
        }
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record FilterCondition(string Field, string Operator, string Value, decimal Bytes, DateTime Moment, Regex? Pattern);
}
