using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Processing;

namespace FlowForge.Core.Nodes.Transforms;

public class ImageResizeNode : ITransformNode
{
    private static readonly DecoderOptions SafeDecoderOptions = new()
    {
        MaxFrames = 1
    };

    private readonly ILogger<ImageResizeNode> _logger;

    public ImageResizeNode(ILogger<ImageResizeNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "ImageResize";

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("width", ConfigFieldType.Int, Label: "Width (px)", Description: "Target width in pixels (leave blank to auto-calculate from height)"),
        new ConfigField("height", ConfigFieldType.Int, Label: "Height (px)", Description: "Target height in pixels (leave blank to auto-calculate from width)"),
        new ConfigField("mode", ConfigFieldType.Select, Label: "Resize Mode", DefaultValue: "max",
            Options: new[] { "max", "min", "crop", "pad", "stretch" }, Description: "max: shrink to fit within bounds and never enlarge, crop: fill and trim, pad: fit with margins, stretch: distort to exact size"),
        new ConfigField("maintainAspect", ConfigFieldType.Bool, Label: "Maintain Aspect Ratio", DefaultValue: "true", Description: "Preserve original width-to-height ratio"),
        new ConfigField("dpi", ConfigFieldType.Int, Label: "DPI", Description: "Output resolution in dots per inch (leave blank to keep original)"),
    };

    private int? _width;
    private int? _height;
    private ResizeMode _resizeMode = ResizeMode.Max;
    private bool _maintainAspect = true;
    private int? _dpi;

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (config.TryGetValue("width", out JsonElement widthEl) && widthEl.ValueKind == JsonValueKind.Number)
        {
            _width = widthEl.GetInt32();
        }

        if (config.TryGetValue("height", out JsonElement heightEl) && heightEl.ValueKind == JsonValueKind.Number)
        {
            _height = heightEl.GetInt32();
        }

        if (_width is null && _height is null)
        {
            throw new NodeConfigurationException("Image Resize: no size is set. Write a number of pixels under Width, Height or both ('width' and 'height' in the pipeline file).");
        }

        if (_width.HasValue && (_width.Value < 1 || _width.Value > 32768))
        {
            throw new NodeConfigurationException("Image Resize: 'width' must be between 1 and 32768.");
        }

        if (_height.HasValue && (_height.Value < 1 || _height.Value > 32768))
        {
            throw new NodeConfigurationException("Image Resize: 'height' must be between 1 and 32768.");
        }

        string mode = "max";
        if (config.TryGetValue("mode", out JsonElement modeEl) && modeEl.ValueKind == JsonValueKind.String)
        {
            mode = (modeEl.GetString() ?? "max").ToLowerInvariant();
        }

        _resizeMode = mode switch
        {
            "max" => ResizeMode.Max,
            "min" => ResizeMode.Min,
            "crop" => ResizeMode.Crop,
            "pad" => ResizeMode.Pad,
            "stretch" => ResizeMode.Stretch,
            _ => ResizeMode.Max
        };

        if (config.TryGetValue("maintainAspect", out JsonElement aspectEl))
        {
            _maintainAspect = aspectEl.GetBoolean();
        }

        if (config.TryGetValue("dpi", out JsonElement dpiEl) && dpiEl.ValueKind == JsonValueKind.Number)
        {
            _dpi = dpiEl.GetInt32();
        }

        _logger.LogDebug("ImageResize: configured with Width={Width}, Height={Height}, Mode={Mode}, MaintainAspect={MaintainAspect}, DPI={DPI}",
            _width, _height, _resizeMode, _maintainAspect, _dpi);
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        ResizeMode effectiveMode = _maintainAspect ? _resizeMode : ResizeMode.Stretch;

        IImageFormat? format = OutputFormat(job);
        if (PreDecodeChecks.FailIfHeic(job, TypeKey, _logger)
            || PreDecodeChecks.FailIfTargetUnresolved(job, TypeKey, format?.Name, $"no output format matches the extension '{job.Extension}'.", _logger)
            || PreDecodeChecks.FailIfTooLarge(job, TypeKey, _logger))
        {
            return new[] { job };
        }

        if (context.DryRun)
        {
            job.MarkContentRewrittenAtRun();
            job.NodeLog.Add(effectiveMode == ResizeMode.Max
                ? $"ImageResize: would shrink to fit {DescribeBox()}; a picture that already fits keeps its size"
                : $"ImageResize: would resize to {_width ?? 0}x{_height ?? 0} ({_resizeMode})");
            return new[] { job };
        }

        if (await BigTiffGuard.RejectIfBigTiffAsync(job, TypeKey, _logger, ct).ConfigureAwait(false)
            || await TiledFaxGuard.RejectIfTiledFaxAsync(job, TypeKey, _logger, ct).ConfigureAwait(false))
        {
            return new[] { job };
        }

        // Not null: an unresolved format failed the job above.
        IImageFormat outputFormat = format!;
        IImageEncoder encoder = EncoderFor(outputFormat);
        string staged = context.NewStagingPath("." + outputFormat.FileExtensions.First());
        bool referenced = false;
        try
        {
            using Image image = await Image.LoadAsync(SafeDecoderOptions, job.ContentPath, ct).ConfigureAwait(false);

            bool fits = effectiveMode == ResizeMode.Max && AlreadyFits(image);
            if (!fits)
            {
                Resize(image, effectiveMode);
            }

            if (_dpi.HasValue)
            {
                // PNG and some JPEG files count per metre or centimetre; the number alone would keep that unit.
                image.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;
                image.Metadata.HorizontalResolution = _dpi.Value;
                image.Metadata.VerticalResolution = _dpi.Value;
            }

            await image.SaveAsync(staged, encoder, ct).ConfigureAwait(false);
            context.SetContent(job, staged);
            referenced = true;

            job.NodeLog.Add(fits
                ? $"ImageResize: already fits {DescribeBox()}, kept at {image.Width}x{image.Height}"
                : $"ImageResize: resized to {image.Width}x{image.Height} ({_resizeMode})");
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
                    _logger.LogWarning(ex, "ImageResize: failed to clean up staged file {StagedPath}", staged);
                }
            }
        }
    }

    /// <summary>A side that is not set limits nothing. The library's own Max would enlarge such a picture.</summary>
    private bool AlreadyFits(Image image) =>
        image.Width <= (_width ?? int.MaxValue) && image.Height <= (_height ?? int.MaxValue);

    private void Resize(Image image, ResizeMode mode)
    {
        // If only one dimension specified, set the other to 0 so ImageSharp auto-calculates
        var options = new ResizeOptions
        {
            Size = new Size(_width ?? 0, _height ?? 0),
            Mode = mode
        };

        image.Mutate(x => x.Resize(options));
    }

    private string DescribeBox() => (_width, _height) switch
    {
        (int width, int height) => $"{width}x{height}",
        (int width, null) => $"width {width}",
        _ => $"height {_height}",
    };

    /// <summary>The format the file's name asks for, never the staged file's; null when none matches.</summary>
    private static IImageFormat? OutputFormat(FileJob job) =>
        Configuration.Default.ImageFormatsManager.TryFindFormatByFileExtension(job.Extension.TrimStart('.'), out IImageFormat? format)
            ? format
            : null;

    private static IImageEncoder EncoderFor(IImageFormat format)
    {
        IImageEncoder encoder = Configuration.Default.ImageFormatsManager.GetEncoder(format);

        // The image library's CCITT fax encoders are unsafe, so TIFF output is always LZW.
        return encoder is TiffEncoder ? new TiffEncoder { Compression = TiffCompression.Lzw } : encoder;
    }
}
