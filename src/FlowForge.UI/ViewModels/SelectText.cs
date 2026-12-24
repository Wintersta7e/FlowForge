using System;
using System.Linq;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.UI.ViewModels;

/// <summary>A list setting's text beside its options: the one place the inspector and a job's page tell whether a value is on the list.</summary>
internal static class SelectText
{
    /// <summary>The option the step takes <paramref name="text"/> for; null when there is none.</summary>
    public static string? OptionFor(ConfigField? field, string? text) => field?.Options?.FirstOrDefault(option =>
        string.Equals(option, text, field.OptionsMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));

    /// <summary>The value with a mark, on one line, when it is set and not on the list; null otherwise. A blank value is not set.</summary>
    public static string? OffListNote(ConfigField? field, string? text) =>
        field?.Type != ConfigFieldType.Select || string.IsNullOrWhiteSpace(text) || OptionFor(field, text) is not null
            ? null
            : $"{string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))} (not available)";
}
