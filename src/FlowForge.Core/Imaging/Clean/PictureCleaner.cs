namespace FlowForge.Core.Imaging.Clean;

/// <summary>
/// Takes out of a picture file everything the picture does not need to be shown as it was. Each format has a list of
/// the parts that are copied; whatever is not on it stays behind, also what no one has heard of yet.
/// </summary>
internal static class PictureCleaner
{
    /// <summary>The cleaned file, as the parts to write one after the other. Most of them lie in <paramref name="file"/> itself.</summary>
    /// <exception cref="InvalidDataException">The file is not built as its format asks; the message says where, for the log.</exception>
    internal static IReadOnlyList<ReadOnlyMemory<byte>> Clean(ReadOnlyMemory<byte> file, ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => JpegCleaner.Clean(file),
        ImageFormat.Png => PngCleaner.Clean(file),
        ImageFormat.WebP => WebpCleaner.Clean(file),
        _ => throw new InvalidDataException($"no list for {format}"),
    };
}
