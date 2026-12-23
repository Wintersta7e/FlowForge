using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// The one answer that gives several settings the values they have. A folder's setting may name a subfolder that is
/// added to the answer.
/// </summary>
internal static class SharedAnswer
{
    /// <summary>How the names of folders compare on the system the app runs on.</summary>
    public static StringComparison FolderNames => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The answer, spelled as the first setting has it; null when no single answer gives them all.</summary>
    public static string? Of(IReadOnlyList<(string Value, string? Subfolder)> settings, bool isFolder, StringComparison folderNames)
    {
        var answers = settings.Select(setting => AnswerIn(setting.Value, setting.Subfolder, folderNames)).ToList();
        return answers.TrueForAll(answer => answer is not null && string.Equals(Bare(answer), Bare(answers[0]!), isFolder ? folderNames : StringComparison.Ordinal))
            ? answers[0]
            : null;

        string Bare(string answer) => isFolder ? Path.TrimEndingDirectorySeparator(answer) : answer;
    }

    // The answer that would give a setting its value; null when none would.
    private static string? AnswerIn(string value, string? subfolder, StringComparison folderNames)
    {
        if (subfolder is null || value.Length == 0)
        {
            return value;
        }

        // Either separator: a file made on one system opens on another with its paths as they were.
        int cut = value.Length - subfolder.Length - 1;
        if (cut < 0 || value[cut] is not ('/' or '\\') || !value.EndsWith(subfolder, folderNames))
        {
            return null;
        }

        string folder = value[..cut];
        return folder.Length == 0 || folder[^1] == ':' ? value[..(cut + 1)] : folder;
    }
}
