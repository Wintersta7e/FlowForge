using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Imaging.Clean;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Transforms;

/// <summary>
/// Takes everything out of a picture file that is not needed to show the picture. The pixels are not packed again. The
/// result goes on only after it was read back, holds nothing else and shows the same picture; otherwise the file fails.
/// </summary>
public class MetadataRemoveNode : ITransformNode
{
    private const string Unsafe = "This picture is damaged or unusual, so it cannot be cleaned safely. Nothing was saved.";
    private const string OtherKind = "Location and camera data cannot be removed from this kind of file.";
    private const int LongestSignature = 12;

    private readonly ILogger<MetadataRemoveNode> _logger;
    private readonly ImageEngine _engine;
    private readonly Func<ReadOnlyMemory<byte>, ImageFormat, IReadOnlyList<ReadOnlyMemory<byte>>> _clean;

    public MetadataRemoveNode(ILogger<MetadataRemoveNode> logger)
        : this(logger, PictureCleaner.Clean)
    {
    }

    /// <summary>A step that cleans with <paramref name="clean"/>, for the tests of what happens when the cleaning goes wrong.</summary>
    internal MetadataRemoveNode(
        ILogger<MetadataRemoveNode> logger, Func<ReadOnlyMemory<byte>, ImageFormat, IReadOnlyList<ReadOnlyMemory<byte>>> clean)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _engine = new ImageEngine(logger);
        _clean = clean;
    }

    public string TypeKey => "MetadataRemove";

    /// <summary>Empty: there is nothing to set.</summary>
    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = [];

    public void Configure(IDictionary<string, JsonElement> config)
    {
        // Nothing to set.
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // By the name the file has here, so that a dry run says the same.
        if (!ImageFormats.CanClean(ImageFormats.ByExtension(job.Extension)))
        {
            PreDecodeChecks.Fail(job, TypeKey, ImageFormats.IsPictureName(job.CurrentPath) ? NotFrom(job.Extension) : OtherKind, _logger);
            return new[] { job };
        }

        if (PreDecodeChecks.FailIfTooLarge(job, TypeKey, _logger))
        {
            return new[] { job };
        }

        if (context.DryRun)
        {
            // Only the run opens the file and finds one that is damaged, or another kind than its name says.
            job.MarkContentRewrittenAtRun();
            job.MayFailAtRun = true;
            job.NodeLog.Add("MetadataRemove: would remove location, camera data, comments and previews");
            return new[] { job };
        }

        try
        {
            await CleanAsync(job, context, ct).ConfigureAwait(false);
            job.NodeLog.Add("MetadataRemove: removed location, camera data, comments and previews, if there were any");
        }
        catch (ImageRefusedException ex)
        {
            PreDecodeChecks.Fail(job, TypeKey, ex.Message, _logger);
        }
        catch (InvalidDataException ex)
        {
            _logger.LogInformation("{NodeType}: {File} cannot be cleaned: {Reason}", TypeKey, job.OriginalPath, ex.Message);
            PreDecodeChecks.Fail(job, TypeKey, Unsafe, _logger);
        }

        return new[] { job };
    }

    private static string NotFrom(string kind) =>
        $"Location and camera data cannot be removed from a {kind} file. Convert it to {ImageFormats.OneOf(ImageFormats.CleanNames)} first.";

    /// <summary>Judges the file by its content, whatever its name says.</summary>
    private static async Task RefuseOtherContentAsync(string path, CancellationToken ct)
    {
        byte[] start = new byte[LongestSignature];
        FileStream file = File.OpenRead(path);
        await using (file.ConfigureAwait(false))
        {
            int read = await file.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            ImageFormat? format = ImageFormats.Sniff(start.AsSpan(0, read));
            if (!ImageFormats.CanClean(format))
            {
                throw new ImageRefusedException(format is { } known ? NotFrom(ImageFormats.NameOf(known)) : OtherKind);
            }
        }
    }

    private static async Task WriteAsync(string path, IReadOnlyList<ReadOnlyMemory<byte>> parts, CancellationToken ct)
    {
        FileStream file = File.Create(path);
        await using (file.ConfigureAwait(false))
        {
            foreach (ReadOnlyMemory<byte> part in parts)
            {
                await file.WriteAsync(part, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task CleanAsync(FileJob job, RunContext context, CancellationToken ct)
    {
        await RefuseOtherContentAsync(job.ContentPath, ct).ConfigureAwait(false);
        using ImageEngine.SourcePicture source = await _engine.OpenAsync(job.ContentPath, ct).ConfigureAwait(false);
        _engine.ReadWhole(source, ct);

        // The very bytes that were just read whole, not the file once more: it could change in between.
        IReadOnlyList<ReadOnlyMemory<byte>> parts = _clean(source.Bytes, source.Header.Format);
        string staged = context.NewStagingPath(ImageFormats.ExtensionOf(source.Header.Format));
        bool passed = false;
        try
        {
            await WriteAsync(staged, parts, ct).ConfigureAwait(false);
            await RefuseUnlessCleanAsync(source, staged, ct).ConfigureAwait(false);

            // Where no creation date can be set, the first line changes the other date, so the order matters.
            File.SetCreationTimeUtc(staged, File.GetCreationTimeUtc(job.OriginalPath));
            File.SetLastWriteTimeUtc(staged, File.GetLastWriteTimeUtc(job.OriginalPath));
            context.SetContent(job, staged);
            passed = true;
        }
        finally
        {
            if (!passed)
            {
                Delete(staged);
            }
        }
    }

    // Judges the file as it lies on the disk.
    private async Task RefuseUnlessCleanAsync(ImageEngine.SourcePicture source, string staged, CancellationToken ct)
    {
        try
        {
            using ImageEngine.SourcePicture cleaned = await _engine.OpenAsync(staged, ct).ConfigureAwait(false);
            CleanCheck.Verify(cleaned.Bytes, source.Header.Format);
            if (!_engine.ShowTheSame(source, cleaned, ct))
            {
                throw new InvalidDataException("the cleaned file shows another picture");
            }
        }
        catch (ImageRefusedException ex)
        {
            throw new InvalidDataException("the cleaned file cannot be read", ex);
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
            _logger.LogWarning(ex, "{NodeType}: failed to clean up staged file {StagedPath}", TypeKey, staged);
        }
    }
}
