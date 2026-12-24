using System.Globalization;
using System.Text;
using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.FileType;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Xmp;
using MetadataExtractor.Util;
using Microsoft.Extensions.Logging;
using XmpCore;

namespace FlowForge.Core.Nodes.Transforms;

public class MetadataExtractNode : ITransformNode
{
    private readonly ILogger<MetadataExtractNode> _logger;

    // The library asks for the Windows encoding by name when it repairs XMP text a program wrote badly.
    static MetadataExtractNode() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public MetadataExtractNode(ILogger<MetadataExtractNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "MetadataExtract";

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("keys", ConfigFieldType.MultiLine, Label: "Metadata Keys", Required: true,
            Placeholder: "EXIF:DateTaken, File:SizeBytes",
            Description: "Comma-separated keys. File: SizeBytes, CreatedAt, ModifiedAt. EXIF: DateTaken, CameraModel, CameraMake, GPS, FocalLength, ISO"),
    };

    private List<string> _keys = new();

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (!config.TryGetValue("keys", out JsonElement keysEl) ||
            keysEl.ValueKind == JsonValueKind.Null)
        {
            throw new NodeConfigurationException("Metadata Extract: no metadata keys are set. Write them under Metadata Keys ('keys' in the pipeline file), for example EXIF:DateTaken, File:SizeBytes.");
        }

        if (keysEl.ValueKind == JsonValueKind.Array)
        {
            _keys = keysEl.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .ToList();
        }
        else if (keysEl.ValueKind == JsonValueKind.String)
        {
            string raw = keysEl.GetString() ?? string.Empty;
            _keys = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
        }
        else
        {
            throw new NodeConfigurationException("Metadata Extract: 'keys' must be a JSON array or comma-separated string.");
        }

        if (_keys.Count == 0)
        {
            throw new NodeConfigurationException("Metadata Extract: no metadata keys are set. Write them under Metadata Keys ('keys' in the pipeline file), for example EXIF:DateTaken, File:SizeBytes.");
        }
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        bool hasExifKeys = _keys.Any(k => k.StartsWith("EXIF:", StringComparison.OrdinalIgnoreCase));
        if (context.DryRun)
        {
            ReadFileKeysOnly(job);
            job.MayFailAtRun |= hasExifKeys;
            foreach (string key in context.ReadDates ? _keys.Where(IsDateTaken) : [])
            {
                if (await DateTakenAsync(job, context, ct).ConfigureAwait(false) is { } date)
                {
                    job.Metadata[key] = date;
                }
            }

            return [job];
        }

        // Read EXIF metadata at most once per file (PERF-05)
        IReadOnlyList<MetadataExtractor.Directory>? exifDirectories = null;
        if (hasExifKeys)
        {
            exifDirectories = ReadExifDirectories(job);
        }

        foreach (string key in _keys)
        {
            string? value = !IsDateTaken(key) ? ExtractValue(key, job, exifDirectories)
                : await DateTakenAsync(job, context, ct).ConfigureAwait(false);
            if (value != null)
            {
                job.Metadata[key] = value;
            }
            else
            {
                job.NodeLog.Add($"MetadataExtract: WARNING — no value found for key '{key}' in '{Path.GetFileName(job.CurrentPath)}'");
            }
        }

        job.NodeLog.Add($"MetadataExtract: extracted {job.Metadata.Count} keys");
        return [job];
    }

    private static bool IsDateTaken(string key) => key.Equals("EXIF:DateTaken", StringComparison.OrdinalIgnoreCase);

    /// <summary>The date the original was taken, written as cameras do but for the colons, which no name can have.</summary>
    private static async Task<string?> DateTakenAsync(FileJob job, RunContext context, CancellationToken ct) =>
        File.Exists(job.OriginalPath)
            ? (await context.DateTakenAsync(job, ct).ConfigureAwait(false)).Taken?.ToString("yyyy_MM_dd HH_mm_ss", CultureInfo.InvariantCulture)
            : null;

    /// <summary>
    /// A dry run opens no file content, so it reads only the <c>File:</c> keys, from a stat. A marked job's
    /// content was not rewritten as the real run would, so its size is not read and its preview is unresolved.
    /// </summary>
    private void ReadFileKeysOnly(FileJob job)
    {
        bool sizeUnknown = job.PreviewMarker is not null;
        foreach (string key in _keys.Where(k => k.StartsWith("File:", StringComparison.OrdinalIgnoreCase)))
        {
            if (sizeUnknown && key.Equals("File:SizeBytes", StringComparison.OrdinalIgnoreCase))
            {
                job.PreviewMarker = PreviewMarker.Unresolved;
            }
            else if (ExtractFileMetadata(key, job) is { } value)
            {
                job.Metadata[key] = value;
            }
        }

        job.NodeLog.Add($"MetadataExtract: read {job.Metadata.Count} file keys, no file content [dry-run]");
    }

    private static string? ExtractValue(string key, FileJob job, IReadOnlyList<MetadataExtractor.Directory>? exifDirectories)
    {
        if (key.StartsWith("File:", StringComparison.OrdinalIgnoreCase))
        {
            return ExtractFileMetadata(key, job);
        }

        if (key.StartsWith("EXIF:", StringComparison.OrdinalIgnoreCase) && exifDirectories != null)
        {
            // Numbers in a tag are written the way of the current language, and a name must not depend on that.
            CultureInfo language = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                return ExtractExifFromDirectories(key, exifDirectories);
            }
            finally
            {
                CultureInfo.CurrentCulture = language;
            }
        }

        return null;
    }

    private IReadOnlyList<MetadataExtractor.Directory>? ReadExifDirectories(FileJob job)
    {
        string filePath = job.ContentPath;
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            IReadOnlyList<MetadataExtractor.Directory> directories = ReadTags(filePath, out bool xmpUnreadable);
            if (xmpUnreadable || directories.OfType<XmpDirectory>().Any(xmp => xmp.HasError))
            {
                job.NodeLog.Add($"MetadataExtract: WARNING — the XMP data of '{Path.GetFileName(job.CurrentPath)}' could not be read; the other tags were");
            }

            return directories;
        }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException or OperationCanceledException))
        {
            _logger.LogWarning("MetadataExtract: failed to read EXIF from '{FileName}': {ErrorMessage}",
                Path.GetFileName(filePath), ex.Message);
            return null;
        }
    }

    /// <summary>
    /// All tags of a file. One block of XMP that a JPEG has spread over several segments stops the library when it is
    /// damaged, so that file is read once more without XMP.
    /// </summary>
    private static IReadOnlyList<MetadataExtractor.Directory> ReadTags(string filePath, out bool xmpUnreadable)
    {
        xmpUnreadable = false;
        try
        {
            return ImageMetadataReader.ReadMetadata(filePath);
        }
        catch (XmpException)
        {
            xmpUnreadable = true;
        }

        IJpegSegmentMetadataReader[] readers = [.. JpegMetadataReader.AllReaders.Where(reader => reader is not XmpReader)];
        return [.. JpegMetadataReader.ReadMetadata(filePath, readers), new FileTypeDirectory(FileType.Jpeg)];
    }

    private static string? ExtractFileMetadata(string key, FileJob job)
    {
        string fieldName = key["File:".Length..];

        return fieldName.ToLowerInvariant() switch
        {
            "sizebytes" => File.Exists(job.ContentPath) ? new FileInfo(job.ContentPath).Length.ToString(CultureInfo.InvariantCulture) : null,
            "createdat" => OriginalDates.CreatedUtc(job)?.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture),
            "modifiedat" => OriginalDates.ModifiedUtc(job)?.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture),
            _ => null
        };
    }

    private static string? ExtractExifFromDirectories(string key, IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        string fieldName = key["EXIF:".Length..].ToLowerInvariant();

        return fieldName switch
        {
            "cameramodel" => ExtractExifTag(directories, ExifDirectoryBase.TagModel),
            "cameramake" => ExtractExifTag(directories, ExifDirectoryBase.TagMake),
            "gps" => ExtractGps(directories),
            "focallength" => ExtractExifTag(directories, ExifDirectoryBase.TagFocalLength),
            "iso" => ExtractExifTag(directories, ExifDirectoryBase.TagIsoEquivalent),
            _ => ExtractAnyTag(directories, key["EXIF:".Length..])
        };
    }

    private static string? ExtractExifTag(IReadOnlyList<MetadataExtractor.Directory> directories, int tagType)
    {
        foreach (MetadataExtractor.Directory directory in directories)
        {
            if (directory is ExifSubIfdDirectory or ExifIfd0Directory)
            {
                string? description = directory.GetDescription(tagType);
                if (!string.IsNullOrEmpty(description))
                {
                    return NameRules.CleanValue(description).Trim();
                }
            }
        }
        return null;
    }

    private static string? ExtractGps(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        foreach (MetadataExtractor.Directory directory in directories)
        {
            if (directory is GpsDirectory gps && gps.TryGetGeoLocation(out GeoLocation location))
            {
                return $"{location.Latitude:F6},{location.Longitude:F6}";
            }
        }
        return null;
    }

    private static string? ExtractAnyTag(IReadOnlyList<MetadataExtractor.Directory> directories, string tagName)
    {
        foreach (MetadataExtractor.Directory directory in directories)
        {
            foreach (Tag tag in directory.Tags)
            {
                if (tag.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase))
                {
                    return tag.Description != null ? NameRules.CleanValue(tag.Description).Trim() : null;
                }
            }
        }
        return null;
    }
}
