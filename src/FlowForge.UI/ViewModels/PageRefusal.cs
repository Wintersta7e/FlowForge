using System;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// What stands under a box of a job's page when its answer stops a run: one sentence for someone who has never seen
/// a station or a pipeline file. The stations keep their own, exact words everywhere else.
/// </summary>
internal static class PageRefusal
{
    /// <summary>The refusal without the way out that only the canvas shows, "Include Subfolders".</summary>
    public const string ResultsReadAgain = "The results go into the input folder, and the new names make folders there. The next run would pick up "
        + "its own results. Choose another output folder.";

    private const string Size = "Write a size in pixels, from 1 to 32768.";

    /// <summary>
    /// The sentence for one setting. A setting without words of its own gets a plain general sentence, so a page may
    /// ask for anything. <paramref name="field"/> is null for a setting its station does not know, and
    /// <paramref name="answer"/> is what the setting holds, as text.
    /// </summary>
    public static string For(string typeKey, ConfigField? field, string? answer) =>
        ForSetting(typeKey, field, answer, string.IsNullOrWhiteSpace(answer));

    private static string ForSetting(string typeKey, ConfigField? field, string? answer, bool isEmpty) => (typeKey, field?.Key) switch
    {
        ("FolderInput", "path") => "Choose the folder to read from.",
        ("FolderOutput", "path") => "Choose the folder to save to.",
        ("FolderOutput", "backupSuffix") => "Write a dot and a short ending, such as .bak.",
        ("ImageResize", "width" or "height") => Size,
        ("ImageResize", "dpi") => "Write a whole number from 0 to 65535. With 0, each picture keeps its own.",
        ("ImageCompress", "quality") => "Write a number from 1 to 100.",
        ("RenamePattern", "pattern") => isEmpty
            ? $"Write the new name, for example {field!.Placeholder}."
            : RenamePatternNode.WhyRefused(answer!) ?? InGeneral(field, answer, isEmpty),
        ("RenameRegex", "pattern") => isEmpty
            ? "Write the text to look for."
            : @"This text to look for cannot be read. Letters and digits always work; put \ before any other sign.",
        ("RenameRegex", "replacement") => NameRules.HasSeparator(answer ?? string.Empty) ? "Leave out slashes."
            : NameRules.CheckCharacters(answer ?? string.Empty) ?? "Write the text to put in its place.",
        ("RenameAddAffix", "prefix" or "suffix") => isEmpty
            ? "Write the text to add to each name."
            : NameRules.HasSeparator(answer!) || answer!.Contains("..", StringComparison.Ordinal) ? "Leave out slashes and double dots."
            : NameRules.CheckCharacters(answer!) ?? "Leave out slashes and double dots.",
        _ => InGeneral(field, answer, isEmpty),
    };

    private static string InGeneral(ConfigField? field, string? answer, bool isEmpty) => field?.Type switch
    {
        // A list box shows nothing for a value that is not on its list, so the sentence says which one it is.
        ConfigFieldType.Select when field.Options is { Count: > 0 } options =>
            $"{(isEmpty ? "Choose" : $"\"{answer}\" is not available. Choose")} one of these: {string.Join(", ", options)}.",
        ConfigFieldType.Int => "Write a whole number.",
        ConfigFieldType.Bool => "Switch this on or off.",
        ConfigFieldType.FolderPath => "Choose a folder.",
        ConfigFieldType.FilePath => "Choose a file.",
        _ when isEmpty => field?.Placeholder is { Length: > 0 } example ? $"Write an answer here, for example {example}." : "Write an answer here.",
        _ => field?.Placeholder is { Length: > 0 } example ? $"This answer cannot be used. Write it like {example}." : "This answer cannot be used. Write another one.",
    };
}
