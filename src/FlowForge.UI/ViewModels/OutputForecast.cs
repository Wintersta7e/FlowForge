using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Pipeline;

namespace FlowForge.UI.ViewModels;

/// <summary>
/// Says in plain words what a pipeline would write and what becomes of the originals, read from its stations and
/// their settings as they are now. Works on the text of paths only; it never looks at the disk.
/// </summary>
internal static class OutputForecast
{
    private const string NothingArrives = "nothing reaches this folder";

    private static readonly ConfigField ResizeModes = ImageResizeNode.ConfigSchema.Single(field => string.Equals(field.Key, "mode", StringComparison.Ordinal));

    private static readonly (string Key, string Fallback)[] Marks =
    [
        ("MwMoltenHi", "#ffd080"), ("MwMolten", "#ff7a1a"), ("MwCyan", "#2ef0ff"),
        ("MwLime", "#c3ff3e"), ("MwPurple", "#b23eff"), ("MwMag", "#ff2e88"),
    ];

    /// <summary>One line per Folder Output, in the order of the pipeline.</summary>
    public static IReadOnlyList<WrittenFolderViewModel> Of(PipelineGraph graph, NodeRegistry registry) => Outputs(graph)
        .Select((output, i) =>
        {
            string? path = FullPath(output);
            (string key, string fallback) = Marks[i % Marks.Length];
            return new WrittenFolderViewModel(
                path is null ? UnsetName(output, graph, registry) : NameOf(path),
                WhatHappens(output, graph, registry),
                path ?? "no folder chosen yet",
                ThemeHelper.GetBrush(key, fallback));
        })
        .ToList();

    /// <summary>What a run does to the files it reads. Says they stay unchanged only when no output could touch them.</summary>
    public static string FateOfOriginals(PipelineGraph graph)
    {
        var sentences = new List<string>();
        if (Outputs(graph).Any(Moves))
        {
            // With several ways to go, a file can skip one output and still be moved by another, or be copied only.
            sentences.Add(Outputs(graph).All(Moves) && !(graph.Nodes.Any(node => IsType(node, "Filter")) && HasSeveralWays(graph))
                ? "IGNITE deletes an original once all its copies are written. Files that are skipped or fail stay."
                : "IGNITE deletes an original once all its copies are written, if one of them is moved. It stays when a copy fails or none is written.");
        }

        var sources = graph.Nodes.Where(node => IsType(node, "FolderInput")).Select(FullPath).OfType<string>().ToList();
        foreach (NodeDefinition output in Outputs(graph).Where(Replaces))
        {
            string? path = FullPath(output);
            string name = path is null ? "An output" : NameOf(path);

            // Two paths can lead to one folder through a link, which the text of a path does not show.
            sentences.Add(path is not null && sources.Exists(source => Overlap(source, path))
                ? $"IGNITE can write over your originals: {name} replaces files where they are."
                : $"{name} replaces files of the same name. Your originals are changed only if they lie there.");
        }

        return sentences.Count == 0 ? "Your originals are not changed." : string.Join(' ', sentences);
    }

    private static IEnumerable<NodeDefinition> Outputs(PipelineGraph graph) => graph.Nodes.Where(node => IsType(node, "FolderOutput"));

    // Two sources can find the same file, which then goes on from each of them.
    private static bool HasSeveralWays(PipelineGraph graph) =>
        graph.Nodes.Count(node => IsType(node, "FolderInput")) > 1 || graph.Connections.GroupBy(pipe => pipe.FromNode).Any(pipes => pipes.Count() > 1);

    private static bool IsType(NodeDefinition node, string typeKey) => string.Equals(node.TypeKey, typeKey, StringComparison.Ordinal);

    private static bool Moves(NodeDefinition output) => string.Equals(Text(output, "mode"), "move", StringComparison.Ordinal);

    // Any value but a plain "no" counts, so the page never promises more than the pipeline holds.
    private static bool Replaces(NodeDefinition output) =>
        output.Config.TryGetValue("overwrite", out JsonElement overwrite) && overwrite.ValueKind != JsonValueKind.False;

    // The same folder, or one inside the other: a file below the outer one can land in the inner one.
    private static bool Overlap(string a, string b) => IsWithin(a, b) || IsWithin(b, a);

    private static bool IsWithin(string folder, string outer) =>
        (Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar)
            .StartsWith(Path.TrimEndingDirectorySeparator(outer) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string? FullPath(NodeDefinition node)
    {
        string? path = Text(node, "path");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Text no path can hold is shown as it was typed.
            return path;
        }
    }

    // The root of a drive has no name of its own.
    private static string NameOf(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    private static string UnsetName(NodeDefinition output, PipelineGraph graph, NodeRegistry registry) =>
        graph.Page?.Questions.SelectMany(q => q.Targets).FirstOrDefault(t => t.Node == output.Id && t.Subfolder is not null)?.Subfolder
            ?? registry.GetDisplayName(output.TypeKey);

    // Walks back from the output to the source, collecting the stations a file passes.
    private static string WhatHappens(NodeDefinition output, PipelineGraph graph, NodeRegistry registry)
    {
        var steps = new Stack<NodeDefinition>();
        var passed = new HashSet<Guid> { output.Id };
        Guid at = output.Id;
        while (true)
        {
            var before = graph.Connections.Where(pipe => pipe.ToNode == at).Select(pipe => pipe.FromNode).Distinct().ToList();
            if (before.Count > 1)
            {
                return string.Join(", ", Describe(steps, registry).Prepend("files from several branches"));
            }

            NodeDefinition? node = before.Count == 0 ? null : graph.Nodes.FirstOrDefault(n => n.Id == before[0]);
            if (node is null || !passed.Add(node.Id))
            {
                return NothingArrives;
            }

            if (registry.IsRegistered(node.TypeKey) && registry.GetCategoryForTypeKey(node.TypeKey) == NodeCategory.Source)
            {
                break;
            }

            steps.Push(node);
            at = node.Id;
        }

        IEnumerable<string> words = Describe(steps, registry);
        bool sameContent = steps.All(step => step.TypeKey is "Filter" or "Sort" or "MetadataExtract" or "RenamePattern" or "RenameRegex" or "RenameAddAffix");
        return string.Join(", ", sameContent ? words.Prepend(Moves(output) ? "unchanged files" : "unchanged copies") : words);
    }

    private static List<string> Describe(IEnumerable<NodeDefinition> steps, NodeRegistry registry) =>
        steps.SelectMany(step => Describe(step, registry)).Distinct(StringComparer.Ordinal).ToList();

    private static IEnumerable<string> Describe(NodeDefinition step, NodeRegistry registry) => step.TypeKey switch
    {
        "ImageResize" => Resized(step),
        "ImageCompress" => Compressed(step),
        "ImageConvert" => [Text(step, "format") is { Length: > 0 } format ? $"converted to {format}" : "format not set"],
        "RenamePattern" or "RenameRegex" or "RenameAddAffix" => MakesFolders(step, registry) ? ["renamed", "sorted into folders"] : ["renamed"],
        "MetadataRemove" => ["without the location and camera data stored in the photo"],
        "Filter" => ["only files that pass the filter"],
        "Sort" or "MetadataExtract" => [],
        _ => [$"changed by {(registry.IsRegistered(step.TypeKey) ? registry.GetDisplayName(step.TypeKey) : step.TypeKey)}"],
    };

    // A step that refuses its settings stops the run, so it makes nothing.
    private static bool MakesFolders(NodeDefinition step, NodeRegistry registry)
    {
        try
        {
            return registry.GetTransform(step).MakesFolders;
        }
        catch (Exception ex) when (ex is NodeConfigurationException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    private static IEnumerable<string> Compressed(NodeDefinition step)
    {
        yield return Number(step, "quality") is { } quality ? $"quality {quality}" : "quality not set";
        if (Text(step, "format") is { Length: > 0 } format)
        {
            yield return $"converted to {format}";
        }
    }

    // As Image Resize reads its settings: a missing or blank mode is "max", a DPI of 0 is none, and keeping the shape is on unless turned off.
    private static IEnumerable<string> Resized(NodeDefinition step)
    {
        int? width = Number(step, "width");
        int? height = Number(step, "height");
        bool distorts = step.Config.TryGetValue("maintainAspect", out JsonElement keeps) && keeps.ValueKind == JsonValueKind.False;
        string? set = step.Config.TryGetValue("mode", out JsonElement value) ? value.ToString() : null;
        string mode = distorts ? "stretch" : string.IsNullOrWhiteSpace(set) ? "max" : set.ToLowerInvariant();
        string size = (width, height) switch
        {
            (null, null) => "size not set",
            (int w, null) => $"{w} px wide",
            (null, int h) => $"{h} px high",
            (int w, int h) => $"{w} \u00d7 {h} px",
        };
        bool box = width is not null && height is not null;
        yield return mode switch
        {
            _ when width is null && height is null => size,

            // It stops the run, so a size would be a promise nobody keeps.
            _ when SelectText.OffListNote(ResizeModes, set) is not null => "resize mode not available",
            "crop" when box => $"cropped to {size}",
            "pad" when box => $"fitted into {size} with margins",
            "stretch" when box => $"stretched to {size}",
            "min" when box => $"shrunk to cover {size}",
            "max" => width == height ? $"at most {width} px" : $"at most {size}",
            "min" => $"at most {size}",
            _ => $"resized to {size}",
        };
        if (Number(step, "dpi") is { } dpi and not 0)
        {
            yield return $"{dpi} dpi";
        }
    }

    private static int? Number(NodeDefinition node, string key) =>
        node.Config.TryGetValue(key, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static string? Text(NodeDefinition node, string key) =>
        node.Config.TryGetValue(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
