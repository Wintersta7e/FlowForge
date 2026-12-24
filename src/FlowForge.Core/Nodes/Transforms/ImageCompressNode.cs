using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;

namespace FlowForge.Core.Nodes.Transforms;

public class ImageCompressNode : ITransformNode
{
    private static readonly DecoderOptions SafeDecoderOptions = new()
    {
        MaxFrames = 1
    };

    private readonly ILogger<ImageCompressNode> _logger;

    public ImageCompressNode(ILogger<ImageCompressNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "ImageCompress";

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("quality", ConfigFieldType.Int, Label: "Quality (1-100)", Required: true, Placeholder: "1-100", Description: "JPEG/WebP quality level (1 = smallest file, 100 = best quality)"),
        new ConfigField("format", ConfigFieldType.Select, Label: "Output Format",
            Options: ImageFormats.CompressTargets, Description: "Format to save as; the file is renamed to match (leave blank to keep each file's own format)"),
    };

    private int _quality = 80;
    private ImageFormat? _format;

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (!config.TryGetValue("quality", out JsonElement qualityEl) ||
            qualityEl.ValueKind != JsonValueKind.Number)
        {
            throw new NodeConfigurationException("Image Compress: no quality is set. Write a number from 1 to 100 under Quality ('quality' in the pipeline file).");
        }

        _quality = qualityEl.GetInt32();
        if (_quality < 1 || _quality > 100)
        {
            throw new NodeConfigurationException("Image Compress: 'quality' must be between 1 and 100.");
        }

        string? format = SettingValue.Of(config, "format");
        if (format is not null)
        {
            _format = ImageFormats.CompressTarget(format)
                ?? throw new NodeConfigurationException(
                    $"Image Compress: '{format}' is not a format it can write. Pick {ImageFormats.OneOf(ImageFormats.CompressTargets)} under Output Format ('format' in the pipeline file); without one, each file keeps its format.");
        }

        _logger.LogDebug("ImageCompress: configured with Quality={Quality}, Format={Format}", _quality, format ?? "original");
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        ImageFormat? target = _format ?? ImageFormats.CompressTargetOf(job.Extension);
        if (PreDecodeChecks.FailIfUnreadableByName(job, TypeKey, _logger)
            || PreDecodeChecks.FailIfTargetUnresolved(
                job, TypeKey, target, ImageFormats.CompressExtensions, "; for others, pick an Output Format", _logger)
            || PreDecodeChecks.FailIfTooLarge(job, TypeKey, _logger))
        {
            return new[] { job };
        }

        if (context.DryRun)
        {
            job.MarkContentRewrittenAtRun();
            NameByFormat(job);
            job.NodeLog.Add($"ImageCompress: would compress to quality={_quality}");
            return new[] { job };
        }

        if (await BigTiffGuard.RejectIfBigTiffAsync(job, TypeKey, _logger, ct).ConfigureAwait(false)
            || await TiledFaxGuard.RejectIfTiledFaxAsync(job, TypeKey, _logger, ct).ConfigureAwait(false))
        {
            return new[] { job };
        }

        // Not null: an unresolved format failed the job above.
        ImageFormat targetFormat = target!.Value;
        IImageEncoder encoder = GetEncoder(targetFormat);
        string staged = context.NewStagingPath(ImageFormats.ExtensionOf(targetFormat));
        bool referenced = false;
        try
        {
            using Image image = await Image.LoadAsync(SafeDecoderOptions, job.ContentPath, ct).ConfigureAwait(false);
            await image.SaveAsync(staged, encoder, ct).ConfigureAwait(false);

            var stagedInfo = new FileInfo(staged);
            if (!stagedInfo.Exists || stagedInfo.Length == 0)
            {
                _logger.LogWarning("ImageCompress: staged file {StagedPath} is missing or empty after save", staged);
                job.Status = FileJobStatus.Failed;
                job.ErrorMessage = "ImageCompress: compressed output is missing or empty. Original preserved.";
                return new[] { job };
            }

            context.SetContent(job, staged);
            referenced = true;
            NameByFormat(job);

            job.NodeLog.Add($"ImageCompress: compressed to quality={_quality} ({stagedInfo.Length} bytes)");
            return new[] { job };
        }
        finally
        {
            if (!referenced)
            {
                try
                {
                    File.Delete(staged);
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "ImageCompress: failed to clean up staged file {StagedPath}", staged);
                }
            }
        }
    }

    /// <summary>
    /// With a format override, gives the file the extension of the format it is encoded in, so a name never
    /// promises one format while holding another's bytes.
    /// </summary>
    private void NameByFormat(FileJob job)
    {
        if (_format is { } format)
        {
            job.CurrentPath = Path.Combine(
                job.DirectoryName,
                Path.GetFileNameWithoutExtension(job.CurrentPath) + ImageFormats.ExtensionOf(format));
        }
    }

    private IImageEncoder GetEncoder(ImageFormat format)
    {
        return format switch
        {
            ImageFormat.Jpeg => new JpegEncoder { Quality = _quality },
            ImageFormat.Png => new PngEncoder { CompressionLevel = QualityToPngCompression(_quality) },
            ImageFormat.WebP => new WebpEncoder { Quality = _quality },
            _ => throw new InvalidOperationException($"No encoder for format '{format}'")
        };
    }

    private static PngCompressionLevel QualityToPngCompression(int quality)
    {
        // Map 1-100 quality to PNG compression levels (inverted: high quality = low compression)
        return quality switch
        {
            >= 90 => PngCompressionLevel.Level1,
            >= 70 => PngCompressionLevel.Level3,
            >= 50 => PngCompressionLevel.Level5,
            >= 30 => PngCompressionLevel.Level7,
            _ => PngCompressionLevel.Level9
        };
    }
}
