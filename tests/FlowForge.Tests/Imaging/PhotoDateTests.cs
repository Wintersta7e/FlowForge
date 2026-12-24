using System.Buffers.Binary;
using System.Globalization;
using FlowForge.Core.Imaging;
using FlowForge.Tests.Helpers;
using FluentAssertions;

namespace FlowForge.Tests.Imaging;

/// <summary>The date a photo was taken, from every kind of file, and what is no date.</summary>
public class PhotoDateTests
{
    private const string Date = "2024:05:06 07:08:09";
    private const string Other = "2020:01:02 03:04:05";

    [Theory]
    [InlineData("2024:05:06 07:08:09", "2024-05-06 07:08:09")]
    [InlineData("2024:05:06 23:59:59+02:00", "2024-05-06 23:59:59")]
    [InlineData("2024:05:06 00:00:01+14:00", "2024-05-06 00:00:01")]
    [InlineData("2024:05:06 00:00:01-11:00", "2024-05-06 00:00:01")]
    [InlineData("2024:05:06 07:08:09.123", "2024-05-06 07:08:09")]
    [InlineData("2024:02:29 00:00:00", "2024-02-29 00:00:00")]
    [InlineData("1900:01:01 00:00:00", "1900-01-01 00:00:00")]
    [InlineData("1904:01:01 00:00:01", "1904-01-01 00:00:01")]
    [InlineData("1970:01:02 00:00:00", "1970-01-02 00:00:00")]
    [InlineData("", "none")]
    [InlineData("                   ", "none")]
    [InlineData("    :  :     :  :  ", "none")]
    [InlineData("0000:00:00 00:00:00", "none")]
    [InlineData("0000:00:00 00:00:00+02:00", "none")]
    [InlineData("0001:01:01 00:00:00", "none")]
    [InlineData("1899:12:31 23:59:59", "none")]
    [InlineData("1904:01:01 00:00:00", "none")]
    [InlineData("1970:01:01 00:00:00", "none")]
    [InlineData("2023:02:29 00:00:00", "none")]
    [InlineData("2024:13:01 00:00:00", "none")]
    [InlineData("2024:05:06 24:00:00", "none")]
    [InlineData("2024:05:06", "unreadable")]
    [InlineData("2024-05-06 07:08:09", "unreadable")]
    [InlineData("06/05/2024 07:08:09", "unreadable")]
    [InlineData("yesterday, or so it was", "unreadable")]
    public void Text_of_a_tag_is_a_date_or_not(string text, string expected) => Say(PhotoDate.Parse(text)).Should().Be(expected);

    [Theory]
    [InlineData(Date, Other, Other, "2024-05-06 07:08:09")]
    [InlineData(null, Date, Other, "2024-05-06 07:08:09")]
    [InlineData(null, null, Date, "2024-05-06 07:08:09")]
    [InlineData("0000:00:00 00:00:00", Date, Other, "2024-05-06 07:08:09")]
    [InlineData("last summer, at the lake", " ", Date, "2024-05-06 07:08:09")]
    [InlineData("last summer, at the lake", null, null, "unreadable")]
    [InlineData(null, null, null, "none")]
    public async Task First_tag_with_a_date_counts_and_the_one_of_the_preview_never(string? original, string? digitized, string? changed, string expected)
    {
        using var dir = new TempDirectory();
        string photo = Path.Combine(dir.Path, "a.jpg");
        DatedPhoto.Jpeg(photo, original, digitized, changed, preview: "2001:01:01 01:01:01");

        Say(await ReadAsync(photo)).Should().Be(expected);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("tiff")]
    [InlineData("webp")]
    [InlineData("webp with a preamble")]
    [InlineData("webp with odd chunks")]
    [InlineData("heic")]
    public async Task Every_kind_of_photo_gives_its_date(string kind)
    {
        using var dir = new TempDirectory();
        string photo = Path.Combine(dir.Path, "photo");
        byte[] exif = DatedPhoto.Exif(Date, Other, Other);
        switch (kind)
        {
            case "jpg":
                DatedPhoto.Jpeg(photo, Date, Other, Other);
                break;
            case "png":
                DatedPhoto.Png(photo, exif);
                break;
            default:
                byte[] content = kind switch
                {
                    "tiff" => exif,
                    "webp" => DatedPhoto.Webp(("VP8X", new byte[10]), ("VP8 ", new byte[50]), ("EXIF", exif)),
                    "webp with a preamble" => DatedPhoto.Webp(("VP8 ", new byte[50]), ("EXIF", [.. "Exif\0\0"u8, .. exif])),
                    "webp with odd chunks" => DatedPhoto.Webp(("ICCP", new byte[3]), ("VP8 ", new byte[51]), ("EXIF", exif), ("XMP ", new byte[1])),
                    _ => DatedPhoto.Heic(exif),
                };
                await File.WriteAllBytesAsync(photo, content);
                break;
        }

        Say(await ReadAsync(photo)).Should().Be("2024-05-06 07:08:09");
    }

    [Theory]
    [InlineData("a text", "none")]
    [InlineData("nothing", "none")]
    [InlineData("a video", "none")]
    [InlineData("a webp without a date", "none")]
    [InlineData("a png without a date", "none")]
    [InlineData("a cut-off jpg", "unreadable")]
    [InlineData("a cut-off png", "unreadable")]
    [InlineData("a cut-off tiff", "unreadable")]
    [InlineData("a heic with a damaged block", "unreadable")]
    [InlineData("a cut-off heic", "none")] // The library does not say that it is cut off.
    [InlineData("a cut-off webp", "unreadable")]
    [InlineData("a webp with a length out of the file", "unreadable")]
    [InlineData("a webp with the largest length", "unreadable")]
    [InlineData("a webp of zeros", "unreadable")]
    [InlineData("a webp of countless chunks", "unreadable")]
    [InlineData("a webp with a huge block", "unreadable")]
    public async Task File_without_a_date_or_a_damaged_one_ends_no_run(string kind, string expected)
    {
        using var dir = new TempDirectory();
        string file = Path.Combine(dir.Path, "file");
        byte[] exif = DatedPhoto.Exif(Date);
        byte[] webp = DatedPhoto.Webp(("VP8 ", new byte[50]), ("EXIF", exif));
        DatedPhoto.Jpeg(file, Date);
        byte[] jpg = await File.ReadAllBytesAsync(file);
        DatedPhoto.Png(file, exif);
        byte[] png = await File.ReadAllBytesAsync(file);
        byte[] zeros = DatedPhoto.Webp(("VP8 ", new byte[50]), ("ZERO", new byte[2_000_000]));
        BinaryPrimitives.WriteInt32LittleEndian(zeros.AsSpan(12 + 58 + 4), 0);
        TestFileFactory.CreateTestPng(file, 8, 8);
        byte[] content = kind switch
        {
            "a text" => "Dear diary, today I took a photo."u8.ToArray(),
            "nothing" => [],
            "a video" => [0, 0, 0, 20, .. "ftypisom\0\0\0\0isom"u8, 0, 0, 0, 8, .. "mdat"u8],
            "a webp without a date" => DatedPhoto.Webp(("VP8 ", new byte[50])),
            "a png without a date" => await File.ReadAllBytesAsync(file),
            "a cut-off jpg" => jpg[..40],
            "a cut-off png" => png[..60],
            "a cut-off tiff" => exif[..30],
            "a cut-off heic" => DatedPhoto.Heic(exif)[..100],
            "a heic with a damaged block" => DatedPhoto.Heic(exif[..30]),
            "a cut-off webp" => webp[..^20],
            "a webp with a length out of the file" => With(webp, 16, 5000),
            "a webp with the largest length" => With(webp, 16, uint.MaxValue),
            "a webp of zeros" => zeros,
            "a webp of countless chunks" => DatedPhoto.Webp([.. Enumerable.Repeat(("ANMF", Array.Empty<byte>()), 200_000), ("EXIF", exif)]),
            _ => DatedPhoto.Webp(("EXIF", [.. exif, .. new byte[2_000_000]])),
        };
        await File.WriteAllBytesAsync(file, content);
        var reads = new CountedReads();

        Say(await PhotoDate.ReadAsync(file, reads.Open, CancellationToken.None)).Should().Be(expected);

        reads.Bytes.Should().BeLessThan(64 * 1024);
    }

    [Theory]
    [InlineData("webp")]
    [InlineData("jpg")]
    [InlineData("heic")]
    public async Task Large_photo_is_not_read_whole(string kind)
    {
        using var dir = new TempDirectory();
        string photo = Path.Combine(dir.Path, "photo");
        byte[] exif = DatedPhoto.Exif(Date);
        DatedPhoto.Jpeg(photo, Date);
        byte[] pixels = new byte[6_000_001];
        byte[] content = kind switch
        {
            "webp" => DatedPhoto.Webp(("VP8X", new byte[10]), ("VP8 ", pixels), ("EXIF", exif)),
            "jpg" => [.. await File.ReadAllBytesAsync(photo), .. pixels],
            _ => DatedPhoto.Heic(exif, pixels.Length),
        };
        await File.WriteAllBytesAsync(photo, content);
        var reads = new CountedReads();

        Say(await PhotoDate.ReadAsync(photo, reads.Open, CancellationToken.None)).Should().Be("2024-05-06 07:08:09");

        reads.Bytes.Should().BeLessThan(64 * 1024);
    }

    // The library turns some of these into a damaged file, or into nothing at all.
    [Theory]
    [InlineData("webp", 12)]
    [InlineData("webp", 80)]
    [InlineData("jpg", 1)]
    [InlineData("tiff", 1)]
    [InlineData("tiff", 4096)]
    public async Task Disk_that_refuses_a_read_is_no_missing_date(string kind, int failAfter)
    {
        using var dir = new TempDirectory();
        string photo = Path.Combine(dir.Path, "photo");
        DatedPhoto.Jpeg(photo, Date);
        byte[] exif = DatedPhoto.Exif(Date);
        byte[] far = [.. exif[..8], .. new byte[9000], .. exif[8..]];
        BinaryPrimitives.WriteInt32LittleEndian(far.AsSpan(4), 9008);
        if (kind is not "jpg")
        {
            await File.WriteAllBytesAsync(photo, kind is "tiff" ? far : DatedPhoto.Webp(("VP8 ", new byte[50]), ("EXIF", exif)));
        }

        Func<Task> act = () => PhotoDate.ReadAsync(photo, new CountedReads { FailAfter = failAfter }.Open, CancellationToken.None);

        (await act.Should().ThrowAsync<IOException>()).WithMessage("The disk does not answer.");
    }

    [Fact]
    public async Task File_that_is_not_there_is_no_missing_date()
    {
        Func<Task> act = () => ReadAsync(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.jpg"));

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    private static Task<PhotoDate> ReadAsync(string path) => PhotoDate.ReadAsync(path, PhotoDate.Open, CancellationToken.None);

    private static string Say(PhotoDate date) => date.Taken?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? (date.Unreadable ? "unreadable" : "none");

    private static byte[] With(byte[] file, int at, uint value)
    {
        byte[] changed = [.. file];
        BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(at), value);
        return changed;
    }
}
