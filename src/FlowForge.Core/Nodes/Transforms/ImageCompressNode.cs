using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public class ImageCompressNode : ITransformNode
{
    private readonly ILogger<ImageCompressNode> _logger;
    private readonly PictureStep _step;

    public ImageCompressNode(ILogger<ImageCompressNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _step = new PictureStep(TypeKey, logger);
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

        // Not null: an unresolved format failed the job above.
        var output = new ImageOutput(target!.Value) { Quality = _quality, PngLevel = QualityToPngLevel(_quality) };
        if (await _step.RewriteAsync(job, context, _ => output, ct).ConfigureAwait(false) is { } picture)
        {
            NameByFormat(job);
            job.NodeLog.Add($"ImageCompress: compressed to quality={_quality} ({picture.Length} bytes)");
        }

        return new[] { job };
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

    // A high quality asks for speed: a PNG loses nothing at any level, it is only packed less hard.
    private static int QualityToPngLevel(int quality) => quality switch
    {
        >= 90 => 1,
        >= 70 => 3,
        >= 50 => 5,
        >= 30 => 7,
        _ => 9,
    };
}
