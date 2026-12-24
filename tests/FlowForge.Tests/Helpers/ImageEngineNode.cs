using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Helpers;

/// <summary>A transform that writes every picture as PNG through the image engine, as an image step does.</summary>
internal sealed class ImageEngineNode : ITransformNode
{
    public const string RegisteredTypeKey = "ImageEngineProbe";

    private readonly ImageEngine _engine = new(NullLogger.Instance);

    public string TypeKey => RegisteredTypeKey;

    public void Configure(IDictionary<string, JsonElement> config)
    {
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        try
        {
            using ImageEngine.SourcePicture source = await _engine.OpenAsync(job.ContentPath, ct);
            byte[] picture = _engine.Write(source, new ImageOutput(ImageFormat.Png), ct);
            string staged = context.NewStagingPath(".png");
            await File.WriteAllBytesAsync(staged, picture, ct);
            context.SetContent(job, staged);
        }
        catch (ImageRefusedException ex)
        {
            job.Status = FileJobStatus.Failed;
            job.ErrorMessage = $"{RegisteredTypeKey}: {ex.Message}";
        }

        return [job];
    }
}
