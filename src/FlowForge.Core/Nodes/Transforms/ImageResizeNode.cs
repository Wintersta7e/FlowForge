using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Processing;

namespace FlowForge.Core.Nodes.Transforms;

public class ImageResizeNode : ITransformNode
{
    // JPEG holds a resolution in 16 bits, so no larger number is the same in every format.
    private const int MaxDpi = 65535;

    private static readonly (string Name, ResizeMode Mode)[] Modes =
    [
        ("max", ResizeMode.Max),
        ("min", ResizeMode.Min),
        ("crop", ResizeMode.Crop),
        ("pad", ResizeMode.Pad),
        ("stretch", ResizeMode.Stretch),
    ];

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
            Options: Modes.Select(mode => mode.Name).ToArray(), Description: "max: shrink to fit within bounds and never enlarge, min: shrink but still cover the bounds and never enlarge, crop: fill and trim, pad: fit with margins, stretch: distort to exact size"),
        new ConfigField("maintainAspect", ConfigFieldType.Bool, Label: "Maintain Aspect Ratio", DefaultValue: "true", Description: "Preserve original width-to-height ratio"),
        new ConfigField("dpi", ConfigFieldType.Int, Label: "DPI", Description: $"Output resolution in dots per inch, up to {MaxDpi} (0 or blank keeps the original)"),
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

        if (RefusesMode(config))
        {
            throw new NodeConfigurationException(
                $"Image Resize: '{SettingValue.Of(config, "mode")}' is not a way to resize. Pick {ImageFormats.OneOf(Modes.Select(mode => mode.Name).ToArray())} under Resize Mode ('mode' in the pipeline file).");
        }

        if (RefusesDpi(config))
        {
            throw new NodeConfigurationException(
                $"Image Resize: '{SettingValue.Of(config, "dpi")}' is not a resolution it can write. Write a whole number from 0 to {MaxDpi} under DPI ('dpi' in the pipeline file); 0 keeps what each picture has.");
        }

        if (SettingValue.Of(config, "mode") is { } name)
        {
            _resizeMode = Array.Find(Modes, mode => IsMode(mode.Name, name)).Mode;
        }

        if (config.TryGetValue("maintainAspect", out JsonElement aspectEl))
        {
            _maintainAspect = aspectEl.GetBoolean();
        }

        if (SettingValue.Of(config, "dpi") is not null && config["dpi"].GetInt32() is > 0 and int dpi)
        {
            _dpi = dpi;
        }

        _logger.LogDebug("ImageResize: configured with Width={Width}, Height={Height}, Mode={Mode}, MaintainAspect={MaintainAspect}, DPI={DPI}",
            _width, _height, _resizeMode, _maintainAspect, _dpi);
    }

    /// <summary>True when 'mode' is set to something that is not on the list, which stops the run.</summary>
    internal static bool RefusesMode(IDictionary<string, JsonElement> config) =>
        SettingValue.Of(config, "mode") is { } name && !Array.Exists(Modes, mode => IsMode(mode.Name, name));

    /// <summary>True when 'dpi' is set to something other than a whole number a picture can hold, which stops the run.</summary>
    internal static bool RefusesDpi(IDictionary<string, JsonElement> config) =>
        SettingValue.Of(config, "dpi") is not null
        && !(config["dpi"].ValueKind == JsonValueKind.Number && config["dpi"].TryGetInt32(out int dpi) && dpi is >= 0 and <= MaxDpi);

    private static bool IsMode(string mode, string name) => string.Equals(mode, name, StringComparison.OrdinalIgnoreCase);

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        ResizeMode effectiveMode = _maintainAspect ? _resizeMode : ResizeMode.Stretch;

        // The format the file's name asks for, never the staged file's.
        ImageFormat? target = ImageFormats.ResizeTarget(job.Extension);
        if (PreDecodeChecks.FailIfUnreadableByName(job, TypeKey, _logger)
            || PreDecodeChecks.FailIfTargetUnresolved(job, TypeKey, target, ImageFormats.ResizeExtensions, string.Empty, _logger)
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
        ImageFormat outputFormat = target!.Value;
        IImageEncoder encoder = EncoderFor(outputFormat);
        string staged = context.NewStagingPath(ImageFormats.ExtensionOf(outputFormat));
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

    private static IImageEncoder EncoderFor(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => new JpegEncoder(),
        ImageFormat.Png => new PngEncoder(),
        ImageFormat.WebP => new WebpEncoder(),

        // The image library's CCITT fax encoders are unsafe, so TIFF output is always LZW.
        ImageFormat.Tiff => new TiffEncoder { Compression = TiffCompression.Lzw },
        ImageFormat.Gif => new GifEncoder(),
        _ => throw new InvalidOperationException($"No encoder for format '{format}'"),
    };
}
