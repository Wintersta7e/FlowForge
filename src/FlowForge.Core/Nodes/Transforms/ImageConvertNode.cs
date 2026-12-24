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
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Formats.Webp;

namespace FlowForge.Core.Nodes.Transforms;

public class ImageConvertNode : ITransformNode
{
    private static readonly DecoderOptions SafeDecoderOptions = new()
    {
        MaxFrames = 1
    };

    private const string NothingSet = "Image Convert: no target format is set. Pick one under Target Format ('format' in the pipeline file), for example webp.";

    private readonly ILogger<ImageConvertNode> _logger;

    public ImageConvertNode(ILogger<ImageConvertNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "ImageConvert";

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("format", ConfigFieldType.Select, Label: "Target Format", Required: true,
            Options: ImageFormats.ConvertTargets, Description: "Output image format"),
    };

    private string _format = string.Empty;
    private ImageFormat _target;
    private IImageEncoder _encoder = null!;

    public void Configure(IDictionary<string, JsonElement> config)
    {
        string format = SettingValue.Of(config, "format") ?? throw new NodeConfigurationException(NothingSet);
        _target = ImageFormats.ConvertTarget(format)
            ?? throw new NodeConfigurationException(
                $"Image Convert: '{format}' is not a format it can write. Pick {ImageFormats.OneOf(ImageFormats.ConvertTargets)} under Target Format ('format' in the pipeline file).");
        _format = format.ToLowerInvariant();
        _encoder = CreateEncoder(_target);

        _logger.LogDebug("ImageConvert: configured with TargetFormat={TargetFormat}", _format);
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // Configure refused every format without an encoder, so the target always resolves.
        if (PreDecodeChecks.FailIfUnreadableByName(job, TypeKey, _logger)
            || PreDecodeChecks.FailIfTooLarge(job, TypeKey, _logger))
        {
            return new[] { job };
        }

        string newPath = BuildTargetPath(job);

        if (context.DryRun)
        {
            job.MarkContentRewrittenAtRun();
            job.CurrentPath = newPath;
            job.NodeLog.Add($"ImageConvert: would convert to {_format}");
            return new[] { job };
        }

        if (await BigTiffGuard.RejectIfBigTiffAsync(job, TypeKey, _logger, ct).ConfigureAwait(false)
            || await TiledFaxGuard.RejectIfTiledFaxAsync(job, TypeKey, _logger, ct).ConfigureAwait(false))
        {
            return new[] { job };
        }

        return new[] { await ConvertImageAsync(job, newPath, context, ct).ConfigureAwait(false) };
    }

    private async Task<FileJob> ConvertImageAsync(FileJob job, string newPath, RunContext context, CancellationToken ct)
    {
        string staged = context.NewStagingPath(Path.GetExtension(newPath));
        bool referenced = false;
        try
        {
            using Image image = await Image.LoadAsync(SafeDecoderOptions, job.ContentPath, ct).ConfigureAwait(false);
            await image.SaveAsync(staged, _encoder, ct).ConfigureAwait(false);

            FileInfo outputInfo = new(staged);
            if (!outputInfo.Exists || outputInfo.Length == 0)
            {
                _logger.LogWarning("ImageConvert: staged file {StagedPath} is missing or empty after save", staged);
                job.Status = FileJobStatus.Failed;
                job.ErrorMessage = "ImageConvert: output file is missing or empty after save. Original preserved.";
                return job;
            }

            context.SetContent(job, staged);
            referenced = true;

            string oldName = job.FileName;
            job.CurrentPath = newPath;
            job.NodeLog.Add($"ImageConvert: '{oldName}' → '{job.FileName}'");
            return job;
        }
        finally
        {
            if (!referenced)
            {
                CleanupStagedFile(staged);
            }
        }
    }

    private string BuildTargetPath(FileJob job)
    {
        string nameWithoutExt = Path.GetFileNameWithoutExtension(job.CurrentPath);
        return Path.Combine(job.DirectoryName, nameWithoutExt + ImageFormats.ExtensionOf(_target));
    }

    private void CleanupStagedFile(string stagedPath)
    {
        try
        {
            File.Delete(stagedPath);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "ImageConvert: failed to clean up staged file {StagedPath}", stagedPath);
        }
    }

    private static IImageEncoder CreateEncoder(ImageFormat format)
    {
        return format switch
        {
            ImageFormat.Jpeg => new JpegEncoder(),
            ImageFormat.Png => new PngEncoder(),
            ImageFormat.WebP => new WebpEncoder(),
            ImageFormat.Tiff => new TiffEncoder { Compression = TiffCompression.Lzw },
            _ => throw new InvalidOperationException($"No encoder for format '{format}'")
        };
    }
}
