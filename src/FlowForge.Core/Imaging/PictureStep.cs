using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Imaging;

/// <summary>What the image steps have in common in a live run: one picture is read and its new version staged.</summary>
internal sealed class PictureStep
{
    private readonly string _typeKey;
    private readonly ILogger _logger;
    private readonly ImageEngine _engine;

    internal PictureStep(string typeKey, ILogger logger)
    {
        _typeKey = typeKey;
        _logger = logger;
        _engine = new ImageEngine(logger);
    }

    /// <summary>
    /// Makes the new picture the job's content and returns its length. When the picture is refused, fails the job with
    /// the reason, stages nothing and returns null.
    /// </summary>
    internal async Task<long?> RewriteAsync(FileJob job, RunContext context, ImageOutput output, CancellationToken ct)
    {
        byte[] picture;
        try
        {
            using ImageEngine.SourcePicture source = await _engine.OpenAsync(job.ContentPath, ct).ConfigureAwait(false);
            picture = _engine.Write(source, output, ct);
        }
        catch (ImageRefusedException ex)
        {
            PreDecodeChecks.Fail(job, _typeKey, ex.Message, _logger);
            return null;
        }

        await StageAsync(job, context, picture, ImageFormats.ExtensionOf(output.Format), ct).ConfigureAwait(false);
        return picture.Length;
    }

    private async Task StageAsync(FileJob job, RunContext context, byte[] picture, string extension, CancellationToken ct)
    {
        string staged = context.NewStagingPath(extension);
        bool referenced = false;
        try
        {
            await File.WriteAllBytesAsync(staged, picture, ct).ConfigureAwait(false);
            context.SetContent(job, staged);
            referenced = true;
        }
        finally
        {
            if (!referenced)
            {
                Delete(staged);
            }
        }
    }

    // What cannot be deleted here goes with the run's folder.
    private void Delete(string staged)
    {
        try
        {
            File.Delete(staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "{NodeType}: failed to clean up staged file {StagedPath}", _typeKey, staged);
        }
    }
}
