using FlowForge.Core.Models;
using Microsoft.Extensions.Logging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;

namespace FlowForge.Core.Nodes.Base;

internal static class TiledFaxGuard
{
    /// <summary>
    /// Fails <paramref name="job"/> and returns <see langword="true"/> when its file is a tiled TIFF with fax compression,
    /// or a TIFF whose tags cannot be read well enough to rule that out.
    /// </summary>
    public static async Task<bool> RejectIfTiledFaxAsync(FileJob job, string typeKey, ILogger logger, CancellationToken ct)
    {
        IImageFormat format = await Image.DetectFormatAsync(job.ContentPath, ct).ConfigureAwait(false);
        if (format is not TiffFormat)
        {
            return false;
        }

        // The decoder sizes a fax tile's buffer by the tile but writes rows as wide as the image (GHSA-v76p-62qx-wwq2).
        // Identify reads the tags with the decoder's own parser and decodes no pixels, so the two cannot disagree.
        string reason;
        try
        {
            ImageInfo info = await Image.IdentifyAsync(job.ContentPath, ct).ConfigureAwait(false);
            if (!info.FrameMetadataCollection.Any(IsTiledFax))
            {
                return false;
            }

            reason = "tiled TIFF input with fax compression is not supported.";
        }
        catch (InvalidOperationException)
        {
            // Identify throws this when BitsPerSample is absent, but the decoder still accepts such a fax file.
            reason = "TIFF input without a BitsPerSample tag is not supported.";
        }

        logger.LogWarning("{TypeKey}: refusing {FilePath}: {Reason}", typeKey, job.CurrentPath, reason);
        job.Status = FileJobStatus.Failed;
        job.ErrorMessage = $"{typeKey}: {reason}";
        job.NodeLog.Add(job.ErrorMessage);
        return true;
    }

    private static bool IsTiledFax(ImageFrameMetadata frame)
    {
        return frame.GetTiffMetadata().Compression
                is TiffCompression.Ccitt1D or TiffCompression.CcittGroup3Fax or TiffCompression.CcittGroup4Fax
            && frame.ExifProfile is { } tags
            && (tags.TryGetValue(ExifTag.TileWidth, out _) || tags.TryGetValue(ExifTag.TileLength, out _));
    }
}
