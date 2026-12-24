using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

public class ImageConvertNode : ITransformNode
{
    private const string NothingSet = "Image Convert: no target format is set. Pick one under Target Format ('format' in the pipeline file), for example webp.";

    private readonly ILogger<ImageConvertNode> _logger;
    private readonly PictureStep _step;

    public ImageConvertNode(ILogger<ImageConvertNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _step = new PictureStep(TypeKey, logger);
    }

    public string TypeKey => "ImageConvert";

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("format", ConfigFieldType.Select, Label: "Target Format", Required: true,
            Options: ImageFormats.ConvertTargets, Description: "Output image format"),
    };

    private string _format = string.Empty;
    private ImageFormat _target;

    public void Configure(IDictionary<string, JsonElement> config)
    {
        string format = SettingValue.Of(config, "format") ?? throw new NodeConfigurationException(NothingSet);
        _target = ImageFormats.ConvertTarget(format)
            ?? throw new NodeConfigurationException(
                $"Image Convert: '{format}' is not a format it can write. Pick {ImageFormats.OneOf(ImageFormats.ConvertTargets)} under Target Format ('format' in the pipeline file).");
        _format = format.ToLowerInvariant();

        _logger.LogDebug("ImageConvert: configured with TargetFormat={TargetFormat}", _format);
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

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
            job.NodeLog.Add($"ImageConvert: would convert to {_format}; a picture that is {ImageFormats.NameOf(_target)} already keeps its content");
            return new[] { job };
        }

        if (await _step.RewriteAsync(job, context, _ => new ImageOutput(_target), ct).ConfigureAwait(false) is { } picture)
        {
            string oldName = job.FileName;
            job.CurrentPath = newPath;
            job.NodeLog.Add(picture.Unchanged
                ? $"ImageConvert: '{oldName}' → '{job.FileName}', content unchanged: it is {ImageFormats.NameOf(_target)} already"
                : $"ImageConvert: '{oldName}' → '{job.FileName}'");
        }

        return new[] { job };
    }

    private string BuildTargetPath(FileJob job)
    {
        string nameWithoutExt = Path.GetFileNameWithoutExtension(job.CurrentPath);
        return Path.Combine(job.DirectoryName, nameWithoutExt + ImageFormats.ExtensionOf(_target));
    }
}
