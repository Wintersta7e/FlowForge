using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Imaging;

/// <summary>What the image steps have in common in a live run: one picture is read and its new version staged, if it needs one.</summary>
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
    /// Makes the new picture the job's content. A picture that needs no change is read to its end, as a damaged one must
    /// fail, and the job keeps the file it has. When the picture is refused, fails the job with the reason, stages
    /// nothing and returns null.
    /// </summary>
    /// <param name="job">The file; its content is read.</param>
    /// <param name="context">The run, for the place of the new file.</param>
    /// <param name="choose">Says how to write the picture, once its size is known.</param>
    /// <param name="ct">Stops the work.</param>
    internal async Task<PictureResult?> RewriteAsync(FileJob job, RunContext context, Func<ImageHeader, ImageOutput> choose, CancellationToken ct)
    {
        ImageOutput output;
        byte[] picture;
        try
        {
            using ImageEngine.SourcePicture source = await _engine.OpenAsync(job.ContentPath, ct).ConfigureAwait(false);
            output = choose(source.Header);
            if (output.IsAlready(source.Header))
            {
                _engine.ReadWhole(source, ct);
                return new PictureResult(source.Bytes.Length, Unchanged: true);
            }

            picture = _engine.Write(source, output, ct);
        }
        catch (ImageRefusedException ex)
        {
            PreDecodeChecks.Fail(job, _typeKey, ex.Message, _logger);
            return null;
        }

        await StageAsync(job, context, picture, ImageFormats.ExtensionOf(output.Format), ct).ConfigureAwait(false);
        return new PictureResult(picture.Length, Unchanged: false);
    }

    private async Task StageAsync(FileJob job, RunContext context, byte[] picture, string extension, CancellationToken ct)
    {
        string staged = context.NewStagingPath(extension);
        bool referenced = false;
        try
        {
            await File.WriteAllBytesAsync(staged, picture, ct).ConfigureAwait(false);
            OriginalDates.GiveTo(staged, job);
            context.SetContent(job, staged);
            referenced = true;
            ImageEngine.Watcher?.Invoke(PictureMoment.Staged);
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
