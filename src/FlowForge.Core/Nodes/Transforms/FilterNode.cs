using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public class FilterNode : ITransformNode
{
    private const string ConditionExample = """{"field":"size","operator":"greaterthan","value":"10MB"}""";
    private const string ConditionsMissing = $"Filter: there is no list of conditions. Write one under Conditions ('conditions' in the pipeline file), for example [{ConditionExample}].";

    private static readonly string[] Fields = ["extension", "filename", "size", "createdAt", "modifiedAt"];

    private static readonly string[] Operators =
        ["equals", "notequals", "contains", "startswith", "endswith", "greaterthan", "lessthan", "matches"];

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

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("conditions", ConfigFieldType.JsonArray, Label: "Conditions (JSON)", Required: true,
            Placeholder: "[{\"field\":\"extension\",\"operator\":\"equals\",\"value\":\".jpg\"}]",
            Description: "JSON array of conditions; a file must meet all of them, the rest are skipped. Fields: extension, filename, size, createdAt, modifiedAt. Operators: equals, notequals, contains, startswith, endswith, greaterthan, lessthan, matches. With greaterthan and lessthan, a size is a number of bytes or a number with KB, MB or GB (10MB), and a date is written 2026-05-01 or 2026-05-01T14:30"),
    };

    private List<FilterCondition> _conditions = new();
    private readonly Dictionary<int, Regex> _compiledRegexes = new();

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (!config.TryGetValue("conditions", out JsonElement conditionsElement)
            || !TryGetArray(conditionsElement, out JsonElement conditions))
        {
            throw new NodeConfigurationException(ConditionsMissing);
        }

        _conditions = new List<FilterCondition>();
        _compiledRegexes.Clear();
        int i = 0;
        foreach (JsonElement condElement in conditions.EnumerateArray())
        {
            int number = i + 1;
            string field = ReadPart(condElement, "field", number);
            string op = ReadPart(condElement, "operator", number);
            string value = ReadPart(condElement, "value", number);
            _conditions.Add(ReadCondition(field, op, value, number));

            if (string.Equals(op, "matches", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _compiledRegexes[i] = new Regex(value, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(2));
                }
                catch (ArgumentException ex)
                {
                    throw new NodeConfigurationException($"Filter: Invalid regex pattern '{value}': {ex.Message}", ex);
                }
            }

            i++;
        }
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
            differs |= !Fields.Contains(field, StringComparer.OrdinalIgnoreCase)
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
            // Cache FileInfo once per file for size/date fields (PERF-02)
            bool needsFileInfo = _conditions.Any(c =>
                c.Field is "size" or "createdat" or "modifiedat");
            FileInfo? fileInfo = needsFileInfo ? GetCachedFileInfo(job, context) : null;

            matches = true;
            for (int idx = 0; idx < _conditions.Count; idx++)
            {
                if (!EvaluateCondition(_conditions[idx], idx, job, fileInfo))
                {
                    matches = false;
                    break;
                }
            }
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

    private static string ReadPart(JsonElement condition, string part, int number) =>
        TryReadPart(condition, part, out string text)
            ? text
            : throw new NodeConfigurationException(
                $"Filter: condition {number} has no '{part}' written as text. Each condition needs 'field', 'operator' and 'value', for example {ConditionExample}.");

    /// <summary>The condition with its field and operator lowercased and its size or date read once.</summary>
    private static FilterCondition ReadCondition(string field, string op, string value, int number)
    {
        if (!Fields.Contains(field, StringComparer.OrdinalIgnoreCase))
        {
            throw new NodeConfigurationException(
                $"Filter: condition {number} has the unknown field '{field}'. Fields: {string.Join(", ", Fields)}; for example {ConditionExample}.");
        }

        if (!Operators.Contains(op, StringComparer.OrdinalIgnoreCase))
        {
            throw new NodeConfigurationException(
                $"Filter: condition {number} has the unknown operator '{op}'. Operators: {string.Join(", ", Operators)}; for example {ConditionExample}.");
        }

        decimal bytes = 0;
        DateTime moment = default;
        if (Is(op, "greaterthan") || Is(op, "lessthan"))
        {
            if (Is(field, "size") && !TryReadBytes(value, out bytes))
            {
                throw new NodeConfigurationException(
                    $"Filter: condition {number} compares size with '{value}', which is not a size. Write a number of bytes, or a number with KB, MB or GB; for example 10MB or 1.5GB.");
            }

            if (IsDate(field) && !TryReadMoment(value, out moment))
            {
                throw new NodeConfigurationException(
                    $"Filter: condition {number} compares {field} with '{value}', which is not a date it can read. Write year-month-day, with a time if you need one; for example 2026-05-01 or 2026-05-01T14:30.");
            }
        }

        return new FilterCondition(field.ToLowerInvariant(), op.ToLowerInvariant(), value, bytes, moment);
    }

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

    private bool EvaluateCondition(FilterCondition condition, int index, FileJob job, FileInfo? fileInfo)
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
            "greaterthan" => Compare(condition, fieldValue, fileInfo) > 0,
            "lessthan" => Compare(condition, fieldValue, fileInfo) < 0,
            "matches" => _compiledRegexes.TryGetValue(index, out Regex? compiledRegex)
                ? compiledRegex.IsMatch(fieldValue)
                : Regex.IsMatch(fieldValue, condition.Value, RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)),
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

    private FileInfo? GetCachedFileInfo(FileJob job, RunContext context)
    {
        // In a dry run a marked job's content was not rewritten, so its size and dates are not the real run's.
        if (context.DryRun && job.PreviewMarker is not null)
        {
            job.PreviewMarker = PreviewMarker.Unresolved;
        }

        string path = job.ContentPath;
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

    private sealed record FilterCondition(string Field, string Operator, string Value, decimal Bytes, DateTime Moment);
}
