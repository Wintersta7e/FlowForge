using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.IO;
using MetadataExtractor.Util;

namespace FlowForge.Core.Imaging;

/// <summary>
/// When a photo was taken, as its file says: the time the clock of the camera showed. A time zone in the file is left
/// out, never used to convert, since that could give another day than the one the photographer had.
/// </summary>
/// <param name="Taken">The date; null when the file gives none.</param>
/// <param name="Unreadable">True when there is no date because the file, or what it says there, cannot be read.</param>
internal sealed record PhotoDate(DateTime? Taken, bool Unreadable = false)
{
    // More than any program writes: a JPEG has room for 64 KB.
    private const int LargestExif = 1024 * 1024;

    // An animation has one for each picture. The headers of this many are 32 KB.
    private const int MostWebpChunks = 4000;

    private const string Shape = "yyyy:MM:dd HH:mm:ss";

    private static readonly PhotoDate None = new(Taken: null);

    private static readonly PhotoDate Damaged = new(Taken: null, Unreadable: true);

    /// <summary>What a clock that was never set shows, or a program that had no date writes.</summary>
    private static readonly DateTime[] EmptyClocks = [new(1904, 1, 1, 0, 0, 0, DateTimeKind.Unspecified), new(1970, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)];

    /// <summary>The last one is when the file was last edited, which is all that some files have.</summary>
    private static readonly int[] Tags = [ExifDirectoryBase.TagDateTimeOriginal, ExifDirectoryBase.TagDateTimeDigitized, ExifDirectoryBase.TagDateTime];

    // The library asks for the Windows encoding by name when it repairs XMP text a program wrote badly.
    static PhotoDate() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// Reads the date from the file. A damaged file is <see cref="Unreadable"/>; one that cannot be opened or whose disk
    /// refuses a read throws, since that says nothing about its date.
    /// </summary>
    internal static async Task<PhotoDate> ReadAsync(string path, Func<string, Stream> open, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var file = new WatchedStream(open(path));
        await using (file.ConfigureAwait(false))
        {
            PhotoDate date;
            try
            {
                date = await ReadAsync(file, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The library has no one kind of error for a damaged file.
                date = Damaged;
            }

            return file.Failure is { } failure ? throw new IOException(failure.Message, failure) : date;
        }
    }

    /// <summary>Without a buffer of its own: only what is asked for is read.</summary>
    internal static Stream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, useAsync: true);

    /// <summary>The date in the text of a tag. Only its first 19 characters count; some programs add a time zone.</summary>
    internal static PhotoDate Parse(string text)
    {
        if (text.All(c => c is '0' or ':' or '\0' || char.IsWhiteSpace(c)))
        {
            return None;
        }

        if (text.Length < Shape.Length || !Shape.Index().All(at => char.IsAsciiLetter(at.Item) ? char.IsAsciiDigit(text[at.Index]) : text[at.Index] == at.Item))
        {
            return Damaged;
        }

        return DateTime.TryParseExact(text[..Shape.Length], Shape, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime taken)
            && taken.Year >= 1900 && !EmptyClocks.Contains(taken)
            ? new PhotoDate(taken)
            : None;
    }

    private static async Task<PhotoDate> ReadAsync(Stream file, CancellationToken ct)
    {
        var buffered = new BufferedStream(file, 4096);
        FileType type = FileTypeDetector.DetectFileType(buffered);
        buffered.Position = 0;
        switch (type)
        {
            case FileType.Unknown or FileType.Avi or FileType.Mp3 or FileType.Mp4 or FileType.QuickTime or FileType.Riff or FileType.Wav:
                return None;
            case FileType.WebP:
                return await ReadWebpExifAsync(file, ct).ConfigureAwait(false) is { } exif
                    ? In(new ExifReader().Extract(new ByteArrayReader(exif, exif.AsSpan().StartsWith("Exif\0\0"u8) ? 6 : 0), exifStartOffset: 0))
                    : None;
            case FileType.Jpeg:
                // The other blocks are not needed, and a damaged one of them stops the library.
                return In(JpegMetadataReader.ReadMetadata(buffered, [new ExifReader()]));
            default:
                return In(ImageMetadataReader.ReadMetadata(buffered));
        }
    }

    private static PhotoDate In(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        // The small preview, and further pages, have directories and dates of their own.
        var photo = directories.Where(d => d is ExifIfd0Directory or ExifSubIfdDirectory { Parent: null or ExifIfd0Directory }).ToList();
        bool unreadable = false;
        foreach (string text in Tags.SelectMany(tag => photo.Select(d => d.GetString(tag))).OfType<string>())
        {
            PhotoDate date = Parse(text);
            if (date.Taken is not null)
            {
                return date;
            }

            unreadable |= date.Unreadable;
        }

        return unreadable || photo.Exists(d => d.HasError) || directories.OfType<ErrorDirectory>().Any() ? Damaged : None;
    }

    /// <summary>
    /// The EXIF block of a WebP; null when it has none. The library reads the whole file for it. Here only the head of each
    /// chunk is, and no length is believed that leads out of the file.
    /// </summary>
    private static async Task<byte[]?> ReadWebpExifAsync(Stream file, CancellationToken ct)
    {
        byte[] head = new byte[8];
        file.Position = 0;
        await file.ReadExactlyAsync(head, ct).ConfigureAwait(false);
        long end = Math.Min(file.Length, 8L + BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)));
        long at = 12;
        for (int chunk = 0; at + head.Length <= end; chunk++)
        {
            file.Position = at;
            await file.ReadExactlyAsync(head, ct).ConfigureAwait(false);
            long length = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
            at += head.Length;
            if (chunk == MostWebpChunks || length > end - at || head.AsSpan(0, 4).ContainsAnyExceptInRange((byte)' ', (byte)'~'))
            {
                throw new InvalidDataException("The chunks of the WebP do not fit together.");
            }

            if (head.AsSpan(0, 4).SequenceEqual("EXIF"u8))
            {
                byte[] exif = length <= LargestExif ? new byte[length] : throw new InvalidDataException("The EXIF block of the WebP is too large.");
                await file.ReadExactlyAsync(exif, ct).ConfigureAwait(false);
                return exif;
            }

            at += length + (length % 2);
        }

        return null;
    }
}
