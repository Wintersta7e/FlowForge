using FlowForge.Core.Nodes.Base;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// What stands under a box of a job's page when its answer stops a run: one sentence for someone who has never seen
/// a station or a pipeline file. The stations keep their own, exact words everywhere else.
/// </summary>
internal static class PageRefusal
{
    private const string Size = "Write a size in pixels, from 1 to 32768.";

    /// <summary>
    /// The sentence for one setting. A setting without words of its own gets a plain general sentence, so a page may
    /// ask for anything. <paramref name="field"/> is null for a setting its station does not know.
    /// </summary>
    public static string For(string typeKey, ConfigField? field, bool isEmpty) => (typeKey, field?.Key) switch
    {
        ("FolderInput", "path") => "Choose the folder to read from.",
        ("FolderOutput", "path") => "Choose the folder to save to.",
        ("FolderOutput", "backupSuffix") => "Write a dot and a short ending, such as .bak.",
        ("ImageResize", "width" or "height") => Size,
        ("ImageCompress", "quality") => "Write a number from 1 to 100.",
        ("RenamePattern", "pattern") => isEmpty
            ? $"Write the new name, for example {field!.Placeholder}."
            : "The date in the new name cannot be read. Write it like {date:yyyy-MM-dd}.",
        ("RenameRegex", "pattern") => isEmpty
            ? "Write the text to look for."
            : @"This text to look for cannot be read. Letters and digits always work; put \ before any other sign.",
        ("RenameRegex", "replacement") => "Write the text to put in its place.",
        ("RenameAddAffix", "prefix" or "suffix") => isEmpty
            ? "Write the text to add to each name."
            : "Leave out slashes and double dots.",
        _ => InGeneral(field, isEmpty),
    };

    private static string InGeneral(ConfigField? field, bool isEmpty) => field?.Type switch
    {
        ConfigFieldType.Select when field.Options is { Count: > 0 } options => $"Choose one of these: {string.Join(", ", options)}.",
        ConfigFieldType.Int => "Write a whole number.",
        ConfigFieldType.Bool => "Switch this on or off.",
        ConfigFieldType.FolderPath => "Choose a folder.",
        ConfigFieldType.FilePath => "Choose a file.",
        _ when isEmpty => field?.Placeholder is { Length: > 0 } example ? $"Write an answer here, for example {example}." : "Write an answer here.",
        _ => field?.Placeholder is { Length: > 0 } example ? $"This answer cannot be used. Write it like {example}." : "This answer cannot be used. Write another one.",
    };
}
