using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FlowForge.Core.Pipeline;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// The input and output folders of the pipeline being run, for showing a file's full path the short way. Works on
/// the text of the paths only; it never looks at the disk.
/// </summary>
internal sealed class RunFolders
{
    public static readonly RunFolders None = new([], []);

    // Outermost first, so a file below two input folders shows the longer path.
    private readonly List<string> _inputs;

    // Innermost first, so a file below two output folders shows the name of the one it lies in.
    private readonly List<string> _outputs;

    private RunFolders(IEnumerable<string> inputs, IEnumerable<string> outputs)
    {
        _inputs = inputs.OrderBy(folder => folder.Length).ToList();
        _outputs = outputs.OrderByDescending(folder => folder.Length).ToList();
    }

    public static RunFolders Of(PipelineGraph graph) => new(FoldersOf(graph, "FolderInput"), FoldersOf(graph, "FolderOutput"));

    /// <summary>The path below the input folder, or the file name when the file lies in none of them.</summary>
    public string ShowSource(string full) =>
        _inputs.Select(folder => PathBelow(folder, full)).FirstOrDefault(below => below is not null) ?? Path.GetFileName(full);

    /// <summary>The output folder's own name and the path below it, or the file name when the file lies in none of them.</summary>
    public string ShowDestination(string full)
    {
        foreach (string folder in _outputs)
        {
            if (PathBelow(folder, full) is { } below)
            {
                // The root of a drive has no name of its own.
                string name = Path.GetFileName(folder);
                return Path.Combine(name.Length == 0 ? folder : name, below);
            }
        }

        return Path.GetFileName(full);
    }

    private static List<string> FoldersOf(PipelineGraph graph, string typeKey) => graph.Nodes
        .Where(node => string.Equals(node.TypeKey, typeKey, StringComparison.Ordinal))
        .Select(node => node.Config.TryGetValue("path", out JsonElement path) && path.ValueKind == JsonValueKind.String ? path.GetString() : null)
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!)))
        .ToList();

    // Null when the file is not below the folder. A path on another drive comes back whole.
    private static string? PathBelow(string folder, string full)
    {
        string relative = Path.GetRelativePath(folder, full);
        return Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? null : relative;
    }
}
