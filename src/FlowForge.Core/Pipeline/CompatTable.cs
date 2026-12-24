using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Core.Pipeline;

/// <summary>
/// Every behaviour change between the versions in <see cref="KnownVersions"/>, in the order notices are listed.
/// An entry lands together with the change it describes.
/// </summary>
internal static class CompatTable
{
    // People read these in the window behind the step's name and a colon, and in the command's output. So they use the
    // words the window shows, and a change to the whole pipeline names the steps it is about.
    private const string TiffLzwMessage =
        "TIFF files this step writes are now packed with LZW, whatever the source file used. LZW is lossless: every pixel stays "
        + "as it is. They also no longer say which camera took a photo, and when.";

    private const string CollisionSuffixMessage =
        "When two files of one run get the same name, the later one is now saved with a number at the end (_1, _2 and so on) "
        + "instead of failing or replacing the first. A file that was in the folder before still stays, and the new one fails, "
        + "while Overwrite Existing is off.";

    private const string SourceUnchangedMessage =
        "The steps between the input and the output no longer change, rename or delete files in the input folder. Their results "
        + "now appear only in the output folders.";

    private const string RenameAtOutputMessage =
        "The rename steps no longer look at the input folder or change anything in it. When two files get the same name, that is "
        + "now settled in the output folder, with a number at the end (_1, _2 and so on).";

    private const string MoveAfterDeliveriesMessage =
        "With Mode set to move, this step now copies the result first. It deletes the original only after every output has its copy.";

    private const string CompressRenameMessage =
        "Choosing an Output Format now also changes the ending of the file name, so photo.png saved as WebP becomes photo.webp. "
        + "Before, the file kept its old name.";

    private const string CompressWebpMessage =
        "WebP files this step writes now always follow the Quality number, so they may look a little different and be much smaller. "
        + "Before, that number did nothing for pictures from files that keep every pixel, such as PNG.";

    private const string JpegTransparencyMessage =
        "Pictures that Image Convert, Image Compress or Image Resize saves as JPG now get white where they were transparent, since "
        + "JPG has no transparency. Before, whatever colour was hidden there showed.";

    private const string PictureUnchangedMessage =
        "A picture that Image Convert or Image Resize need not change now keeps its file exactly as it is: it has the wanted format "
        + "and size, and the DPI if one is set. Before, it was saved again, which could cost a JPG or WebP a little quality each time.";

    private const string ResizeDpiMessage =
        "The DPI number is now always dots per inch. Before, a picture that stored its resolution per metre or centimetre, as PNG "
        + "files do, got the number in that unit.";

    private const string FilterReadsMessage =
        "The operators greaterthan and lessthan now compare sizes as numbers (KB, MB and GB are understood) and dates as dates, not "
        + "as text, so other files may pass. A field, operator, size or date this step cannot read now stops the pipeline before it runs.";

    private const string ResizeMaxMessage =
        "With Resize Mode set to max, pictures are no longer enlarged. One that is smaller than the given width and height now keeps its size.";

    private const string ResizeMinMessage =
        "With Resize Mode set to min, a picture now always covers the given width and height, unless it was smaller to begin with. "
        + "Before, some came out smaller than that on one side.";

    private const string ResizeModeMessage =
        "The Resize Mode of this step is a word it does not know, so the pipeline no longer runs. Before, the step worked as max, or "
        + "as stretch with Maintain Aspect Ratio off. Choose max to fit each picture into the width and height, or stretch to get "
        + "exactly that size, as a word like exact may have meant.";

    private const string ResizeDpiRangeMessage =
        "The DPI of this step is not a whole number from 0 to 65535, so the pipeline no longer runs. Before, a number below 0 or one "
        + "written as text was ignored, and one above 65535 came out as a different number in JPG files. Write a number in that "
        + "range; 0 keeps what each picture has.";

    private const string FoldersInNamesMessage = "\"/\" now makes folders. Older versions left the folders out.";

    private const string PatternRefusedMessage =
        "The pattern has a part this step does not know, such as {dat} or YYYY in a date, a time in {date}, which has none, "
        + "or a character Windows does not allow. Older versions wrote such a part into the name, 00 for a time, or left it out; now the run stops until you correct it.";

    private const string TypedCharacterMessage =
        "The text of this step has a character Windows does not allow in a name, such as \":\". Older versions wrote it into the name "
        + "where the system allowed it; now the run stops until you correct it.";

    private const string PatternCleanedMessage = "Characters Windows does not allow, such as \":\", are now written as \"_\".";

    private const string OneLetterDateMessage =
        "A date written with one letter, such as {date:d}, is now that number alone. Older versions wrote a whole date or time there.";

    private const string PictureDatesMessage = "Pictures now keep the date of the original file. Older versions gave them the time of the run.";

    private const string KeptFoldersMessage =
        "\"Preserve Folder Structure\" now works without a base folder, so files go into their folders.";

    private const string ResultsLeftOutMessage =
        "Files in an output folder that lies inside the input folder are no longer read as input. Older versions read their own results again.";

    private const string RoutingMessage =
        "Files now go only where a pipe leads. Before, every file went through every step and into every output. A step that is not on "
        + "a way from an input to an output, or a pipe between steps that do not fit, now stops the pipeline before it runs.";

    private static readonly string RefusedPicturesMessage =
        "The image steps now refuse a picture they cannot keep whole: a damaged or cut-off one, one with several pages or frames, a "
        + $"few rare kinds of TIFF, and any format other than {ImageFormats.OneOf(ImageFormats.Names)}, such as BMP. The file fails and "
        + "stays where it is. Before, such a picture could come out partly grey, or with its first page or frame only.";

    private static readonly string CompressFormatMessage =
        "The Output Format of this step is not one it can write, so the pipeline no longer runs. Before, it ran and this step failed "
        + $"for every file. Choose {ImageFormats.OneOf(ImageFormats.CompressTargets)}, or use an Image Convert step for other formats.";

    private static readonly string ConvertBmpMessage =
        "This step saved pictures as BMP, a format FlowForge no longer writes or opens, so the pipeline no longer runs. Choose "
        + $"{ImageFormats.OneOf(ImageFormats.ConvertTargets)} under Target Format; png keeps every pixel as it is, as BMP did.";

    /// <summary>The built-in node types, for entries that apply to every node of a category.</summary>
    internal static readonly NodeRegistry BuiltInNodes = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);

    internal static IReadOnlyList<CompatEntry> Entries { get; } =
    [
        new("tiff-output-lzw", "1.0", "ImageConvert", null, config => HasValue(config, "format", "tiff"), TiffLzwMessage),
        new("tiff-output-lzw", "1.0", "ImageResize", null, _ => true, TiffLzwMessage),
        new("output-name-collision-suffix", "1.0", null, graph => HasNode(graph, "FolderOutput"), null, CollisionSuffixMessage),
        new("source-files-unchanged", "1.0", null, HasTransform, null, SourceUnchangedMessage),
        new(
            "rename-collision-at-output",
            "1.0",
            null,
            graph => HasNode(graph, "RenamePattern") || HasNode(graph, "RenameRegex") || HasNode(graph, "RenameAddAffix"),
            null,
            RenameAtOutputMessage),
        new("move-after-all-deliveries", "1.0", "FolderOutput", null, IsMove, MoveAfterDeliveriesMessage),
        new("compress-override-renames", "1.0", "ImageCompress", null, config => HasText(config, "format") && !IsCompressFormatThatFailed(config), CompressRenameMessage),
        new("compress-webp-lossy", "1.0", "ImageCompress", null, MayWriteWebp, CompressWebpMessage),
        new("image-input-refused", "1.0", null, HasImageStep, null, RefusedPicturesMessage),
        new("jpeg-alpha-flattened", "1.0", null, WritesJpeg, null, JpegTransparencyMessage),
        new("image-unchanged-kept", "1.0", null, MayKeepPictures, null, PictureUnchangedMessage),
        new("resize-max-never-enlarges", "1.0", "ImageResize", null, IsResizeMax, ResizeMaxMessage),
        new("resize-min-covers", "1.0", "ImageResize", null, IsResizeMinWithBothSides, ResizeMinMessage),
        new("resize-dpi-per-inch", "1.0", "ImageResize", null, config => HasNumber(config, "dpi") && !ImageResizeNode.RefusesDpi(config), ResizeDpiMessage),
        new("resize-mode-unknown", "1.0", "ImageResize", null, ImageResizeNode.RefusesMode, ResizeModeMessage),
        new("resize-dpi-out-of-range", "1.0", "ImageResize", null, IsDpiThatRan, ResizeDpiRangeMessage),
        new("compress-format-invalid", "1.0", "ImageCompress", null, IsCompressFormatThatFailed, CompressFormatMessage),
        new("convert-format-unsupported", "1.0", "ImageConvert", null, config => HasValue(config, "format", "bmp"), ConvertBmpMessage),
        new("filter-reads-sizes-and-dates", "1.0", "Filter", null, FilterNode.ReadsDifferentlyThanText, FilterReadsMessage),
        new("pattern-makes-folders", "1.0", "RenamePattern", null, config => HasPattern(config, RenamePatternNode.HasFolders), FoldersInNamesMessage),
        new("pattern-makes-folders", "1.0", "RenameRegex", null, RenameRegexNode.HasTypedFolders, FoldersInNamesMessage),
        new("pattern-part-refused", "1.0", "RenamePattern", null, config => HasPattern(config, RenamePatternNode.RefusesWhatRan), PatternRefusedMessage),
        new("typed-character-refused", "1.0", "RenameRegex", null, RenameRegexNode.RefusesCharacters, TypedCharacterMessage),
        new("typed-character-refused", "1.0", "RenameAddAffix", null, RenameAddAffixNode.RefusesCharacters, TypedCharacterMessage),
        new("pattern-characters-replaced", "1.0", "RenamePattern", null, config => HasPattern(config, RenamePatternNode.CleansValues), PatternCleanedMessage),
        new("pattern-one-letter-date", "1.0", "RenamePattern", null, config => HasPattern(config, RenamePatternNode.HasOneLetterDate), OneLetterDateMessage),
        new("picture-dates-kept", "1.0", null, HasImageStep, null, PictureDatesMessage),
        new("structure-kept-without-base", "1.0", "FolderOutput", null, KeepsFoldersWithoutBase, KeptFoldersMessage),
        new("results-left-out", "1.0", null, ReadsAnOutputFolder, null, ResultsLeftOutMessage),
        new("graph-runs-along-connections", "1.0", null, RunsDifferentlyAlongConnections, null, RoutingMessage),
    ];

    /// <summary>
    /// The notices for a file saved at <paramref name="fileVersion"/>: every entry from that version up to, not
    /// including, the current one, in table order and then node order.
    /// </summary>
    internal static IReadOnlyList<CompatNotice> NoticesFor(PipelineGraph graph, string fileVersion)
    {
        int file = IndexOf(fileVersion);
        int current = IndexOf(KnownVersions.Current);
        var notices = new List<CompatNotice>();
        foreach (CompatEntry entry in Entries)
        {
            int applies = IndexOf(entry.Version);
            if (applies < file || applies >= current)
            {
                continue;
            }

            if (entry.TypeKey is null)
            {
                if (entry.GraphPredicate?.Invoke(graph) == true)
                {
                    notices.Add(new CompatNotice(entry.Code, null, null, entry.Message));
                }

                continue;
            }

            notices.AddRange(graph.Nodes
                .Where(n => string.Equals(n.TypeKey, entry.TypeKey, StringComparison.Ordinal)
                    && entry.ConfigPredicate?.Invoke(n.Config) == true)
                .Select(n => new CompatNotice(entry.Code, n.Id, n.TypeKey, entry.Message)));
        }

        return notices;
    }

    private static int IndexOf(string version)
    {
        for (int i = 0; i < KnownVersions.All.Count; i++)
        {
            if (string.Equals(KnownVersions.All[i], version, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new ArgumentException($"Unknown pipeline version '{version}'.", nameof(version));
    }

    private static bool HasNode(PipelineGraph graph, string typeKey) =>
        graph.Nodes.Any(n => string.Equals(n.TypeKey, typeKey, StringComparison.Ordinal));

    private static bool HasImageStep(PipelineGraph graph) =>
        graph.Nodes.Any(n => n.TypeKey is "ImageConvert" or "ImageCompress" or "ImageResize");

    /// <summary>
    /// True when a step can meet a picture that is already what it would make of it. A step whose settings stop the run
    /// meets none, and Image Compress packs every picture again.
    /// </summary>
    private static bool MayKeepPictures(PipelineGraph graph) => graph.Nodes.Any(n => n.TypeKey switch
    {
        "ImageConvert" => SettingValue.Of(n.Config, "format") is { } format && ImageFormats.ConvertTarget(format) is not null,
        "ImageResize" => (HasNumber(n.Config, "width") || HasNumber(n.Config, "height"))
            && !ImageResizeNode.RefusesMode(n.Config) && !ImageResizeNode.RefusesDpi(n.Config),
        _ => false,
    });

    private static bool HasTransform(PipelineGraph graph) =>
        graph.Nodes.Any(n => BuiltInNodes.IsRegistered(n.TypeKey)
            && BuiltInNodes.GetCategoryForTypeKey(n.TypeKey) == NodeCategory.Transform);

    /// <summary>
    /// True when the run refuses the graph or it is not one chain from a single source to a single output
    /// (repeated connections count once). A single chain runs as it did when every transform ran on every
    /// file and every output received every file.
    /// </summary>
    private static bool RunsDifferentlyAlongConnections(PipelineGraph graph)
    {
        GraphValidationResult validation = PipelineGraphValidator.Validate(graph, BuiltInNodes);
        if (!validation.IsValid)
        {
            return true;
        }

        var incoming = new Dictionary<Guid, int>();
        var outgoing = new Dictionary<Guid, int>();
        foreach (Connection connection in validation.Connections)
        {
            outgoing[connection.FromNode] = outgoing.GetValueOrDefault(connection.FromNode) + 1;
            incoming[connection.ToNode] = incoming.GetValueOrDefault(connection.ToNode) + 1;
        }

        return incoming.Values.Any(count => count > 1)
            || outgoing.Values.Any(count => count > 1)
            || graph.Nodes.Count(n => BuiltInNodes.GetCategoryForTypeKey(n.TypeKey) == NodeCategory.Source) > 1
            || graph.Nodes.Count(n => BuiltInNodes.GetCategoryForTypeKey(n.TypeKey) == NodeCategory.Output) > 1;
    }

    private static bool IsMove(IDictionary<string, JsonElement> config) =>
        config.TryGetValue("mode", out JsonElement element)
        && element.ValueKind == JsonValueKind.String
        && string.Equals(element.GetString(), "move", StringComparison.Ordinal);

    /// <summary>Also true for a missing or unknown mode, which ran as 'max'.</summary>
    private static bool IsResizeMax(IDictionary<string, JsonElement> config) =>
        !HasValue(config, "mode", "min") && !HasValue(config, "mode", "crop")
        && !HasValue(config, "mode", "pad") && !HasValue(config, "mode", "stretch")
        && !(config.TryGetValue("maintainAspect", out JsonElement keepsAspect) && keepsAspect.ValueKind == JsonValueKind.False);

    private static bool IsResizeMinWithBothSides(IDictionary<string, JsonElement> config) =>
        HasValue(config, "mode", "min") && HasNumber(config, "width") && HasNumber(config, "height")
        && !(config.TryGetValue("maintainAspect", out JsonElement keepsAspect) && keepsAspect.ValueKind == JsonValueKind.False);

    /// <summary>A refused 'dpi' the step ran with before. A number that is not whole, or too long, was refused all along.</summary>
    private static bool IsDpiThatRan(IDictionary<string, JsonElement> config) =>
        ImageResizeNode.RefusesDpi(config) && (config["dpi"].ValueKind != JsonValueKind.Number || config["dpi"].TryGetInt32(out _));

    /// <summary>A format that made every file fail. One that is not text was ignored, and the refusal alone says so now.</summary>
    private static bool IsCompressFormatThatFailed(IDictionary<string, JsonElement> config) =>
        HasText(config, "format") && SettingValue.Of(config, "format") is { } format && ImageFormats.CompressTarget(format) is null;

    /// <summary>Also true without a format, when each file keeps its own.</summary>
    private static bool MayWriteWebp(IDictionary<string, JsonElement> config) =>
        SettingValue.Of(config, "format") is not { } format || ImageFormats.CompressTarget(format) == ImageFormat.WebP;

    /// <summary>
    /// True when a step can turn pictures into JPG. A file that is a JPG already has no transparency to lose, so a step
    /// that keeps each file's own format counts only beside a rename that can give a file another ending.
    /// </summary>
    private static bool WritesJpeg(PipelineGraph graph)
    {
        bool endingsChange = HasNode(graph, "RenamePattern") || HasNode(graph, "RenameRegex");
        return graph.Nodes.Any(n => n.TypeKey switch
        {
            "ImageConvert" or "ImageCompress" when SettingValue.Of(n.Config, "format") is { } format => ImageFormats.ConvertTarget(format) == ImageFormat.Jpeg,
            "ImageCompress" or "ImageResize" => endingsChange,
            _ => false,
        });
    }

    private static bool HasPattern(IDictionary<string, JsonElement> config, Func<string, bool> applies) =>
        SettingValue.Of(config, "pattern") is { } pattern && applies(pattern);

    private static bool KeepsFoldersWithoutBase(IDictionary<string, JsonElement> config) =>
        config.TryGetValue("preserveStructure", out JsonElement keeps) && keeps.ValueKind == JsonValueKind.True && !HasText(config, "sourceBasePath");

    /// <summary>Goes by the text of the paths: opening a file asks no disk, which may be one that is not connected.</summary>
    private static bool ReadsAnOutputFolder(PipelineGraph graph)
    {
        string[] outputs = [.. FoldersOf(graph, "FolderOutput", _ => true)];
        return FoldersOf(graph, "FolderInput", config => config.TryGetValue("recursive", out JsonElement recursive) && recursive.ValueKind == JsonValueKind.True)
            .Any(input => Array.Exists(outputs, output => PathGuard.RelativeWithin(output, input) is { Length: > 0 }));
    }

    private static IEnumerable<string> FoldersOf(PipelineGraph graph, string typeKey, Func<IDictionary<string, JsonElement>, bool> counts) => graph.Nodes
        .Where(n => string.Equals(n.TypeKey, typeKey, StringComparison.Ordinal) && counts(n.Config))
        .Select(n => SettingValue.Of(n.Config, "path"))
        .OfType<string>()
        .Where(path => !string.IsNullOrWhiteSpace(path) && !path.Contains('\0', StringComparison.Ordinal));

    private static bool HasNumber(IDictionary<string, JsonElement> config, string key) =>
        config.TryGetValue(key, out JsonElement element) && element.ValueKind == JsonValueKind.Number;

    private static bool HasText(IDictionary<string, JsonElement> config, string key) =>
        config.TryGetValue(key, out JsonElement element)
        && element.ValueKind == JsonValueKind.String
        && !string.IsNullOrEmpty(element.GetString());

    private static bool HasValue(IDictionary<string, JsonElement> config, string key, string value) =>
        config.TryGetValue(key, out JsonElement element)
        && element.ValueKind == JsonValueKind.String
        && string.Equals(element.GetString(), value, StringComparison.OrdinalIgnoreCase);
}
