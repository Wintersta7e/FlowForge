using System;
using System.Collections.Generic;
using System.Linq;
using FlowForge.Core.Nodes.Transforms;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// The plain words the Filter's form has for what a pipeline file writes. Which fields and comparisons there are, and
/// what is wrong with a condition, is for <see cref="FilterNode"/> to say.
/// </summary>
internal static class FilterWords
{
    public static IReadOnlyList<string> FieldLabels { get; } = FilterNode.Fields.Select(field => LabelOf(field)).ToList();

    public static string LabelOf(FilterField field) => field.Key switch
    {
        "extension" => "File ending",
        "filename" => "File name",
        "size" => "Size",
        "createdAt" => "Created",
        "modifiedAt" => "Changed",
        _ => field.Key,
    };

    /// <summary>A date is not larger than another one, so the two orders have words of their own there.</summary>
    public static string LabelOf(string op, FilterField? field) => op switch
    {
        "equals" => "is",
        "notequals" => "is not",
        "contains" => "contains",
        "startswith" => "starts with",
        "endswith" => "ends with",
        "matches" => "fits the pattern",
        "greaterthan" => IsDate(field) ? "from" : "larger than",
        "lessthan" => IsDate(field) ? "before" : "smaller than",
        _ => op,
    };

    /// <summary>What stands under a condition; null when there is nothing to say.</summary>
    public static string? For(FilterFinding finding, string? field, string? op) => finding switch
    {
        FilterFinding.None => null,
        FilterFinding.FieldMissing => "Pick what to look at.",
        FilterFinding.OperatorMissing => "Pick how to compare.",
        FilterFinding.ValueMissing => "This value cannot be read. Type it again.",
        FilterFinding.FieldUnknown => $"FlowForge cannot look at \"{field}\". Pick something from the list.",
        FilterFinding.OperatorUnknown => $"FlowForge cannot compare with \"{op}\". Pick something from the list.",
        FilterFinding.NotASize => "This is not a size. Write a number with KB, MB or GB, such as 10MB.",
        FilterFinding.NotADate => "This is not a date. Write year-month-day, such as 2026-05-01.",
        FilterFinding.NotAPattern => @"This pattern cannot be read. Letters and digits always work; put \ before any other sign.",
        FilterFinding.EndingWithoutDot => "Endings start with a dot, such as .jpg.",
        _ => throw new ArgumentOutOfRangeException(nameof(finding), finding, "No words for this finding."),
    };

    private static bool IsDate(FilterField? field) => field?.Key is "createdAt" or "modifiedAt";
}
