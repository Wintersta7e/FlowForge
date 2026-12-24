using System.Buffers.Binary;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Helpers;

/// <summary>The readers the picture tests rely on, checked against files whose content is known beforehand.</summary>
public class PictureReaderTests
{
    private const uint Uncompressed = 1;
    private const uint Lzw = 5;

    private readonly ITestOutputHelper _output;

    public PictureReaderTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("photo-tagged.jpg", "JPEG", 160, 120)]
    [InlineData("photo-mixed-quality.jpg", "JPEG", 160, 120)]
    [InlineData("cmyk.jpg", "JPEG", 160, 120)]
    [InlineData("palette.png", "PNG", 160, 120)]
    [InlineData("gray-16bit.png", "PNG", 64, 48)]
    [InlineData("half-transparent.png", "PNG", 64, 64)]
    [InlineData("animated.png", "PNG", 32, 32)]
    [InlineData("lossless.webp", "WebP", 160, 120)]
    [InlineData("animated.webp", "WebP", 32, 32)]
    [InlineData("photo.gif", "GIF", 160, 120)]
    [InlineData("animated.gif", "GIF", 32, 32)]
    [InlineData("photo-tagged.tiff", "TIFF", 160, 120)]
    [InlineData("two-page.tiff", "TIFF", 32, 32)]
    [InlineData("bigtiff.tiff", "TIFF", 32, 32)]
    [InlineData("cut-lzw.tiff", "TIFF", 160, 120)]
    public void Format_and_size_of_every_fixture_are_read(string fixture, string format, int width, int height)
    {
        string path = TestFileFactory.ImageFixturePath(fixture);

        PictureReader.Format(path).Should().Be(format);
        PictureReader.Size(path).Should().Be((width, height));
        new FileInfo(path).Length.Should().BeLessThan(20 * 1024);
    }

    // One drawn picture, stored by three formats that lose nothing, so three decoders must agree to the last bit.
    [Fact]
    public void Tiff_reader_agrees_with_another_decoder()
    {
        PictureSamples tiff = PictureReader.Pixels(TestFileFactory.ImageFixturePath("photo-tagged.tiff"));
        PictureSamples webp = PictureReader.Pixels(TestFileFactory.ImageFixturePath("lossless.webp"));

        tiff.Channels.Should().Be(3);
        tiff.DifferenceFrom(webp).Should().Be(0);
        (tiff.At(0, 0, 0), tiff.At(0, 0, 1), tiff.At(0, 0, 2)).Should().Be((70, 120, 190), "the drawing starts with this blue");
        (tiff.At(30, 90, 0), tiff.At(30, 90, 1), tiff.At(30, 90, 2)).Should().Be((200, 40, 40), "the house is red");
    }

    // The example of the TIFF 6.0 specification: 7 7 7 8 8 7 7 6 6 is Clear 7 258 8 8 258 6 6 End.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tiff_reader_reads_hand_made_lzw(bool bigEndian)
    {
        using var dir = new TempDirectory();
        string path = WriteTiff(dir, bigEndian, width: 9, height: 1, bits: 8, channels: 1, photometric: 1, Lzw, predictor: 1, [Pack(256, 7, 258, 8, 8, 258, 6, 6, 257)]);

        TiffPictureReader.Read(path).Values.Should().Equal(7, 7, 7, 8, 8, 7, 7, 6, 6);
    }

    [Fact]
    public void Tiff_reader_reads_hand_made_strips_with_the_predictor()
    {
        using var dir = new TempDirectory();
        string path = WriteTiff(dir, bigEndian: false, width: 2, height: 2, bits: 8, channels: 3, photometric: 2, Uncompressed, predictor: 2, [[10, 20, 30, 1, 2, 3], [200, 100, 50, 100, 255, 0]]);

        PictureSamples picture = TiffPictureReader.Read(path);

        picture.Values.Should().Equal(10, 20, 30, 11, 22, 33, 200, 100, 50, 44, 99, 50);
        PictureReader.Size(path).Should().Be((2, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tiff_reader_reads_hand_made_sixteen_bits(bool bigEndian)
    {
        using var dir = new TempDirectory();
        byte[] row = bigEndian ? [0x01, 0x02, 0x00, 0x01, 0xFF, 0xFF] : [0x02, 0x01, 0x01, 0x00, 0xFF, 0xFF];
        string path = WriteTiff(dir, bigEndian, width: 3, height: 1, bits: 16, channels: 1, photometric: 1, Uncompressed, predictor: 2, [row]);

        TiffPictureReader.Read(path).Values.Should().Equal(0x0102, 0x0103, 0x0102);
    }

    [Fact]
    public void Tiff_reader_turns_white_is_zero_around()
    {
        using var dir = new TempDirectory();
        string path = WriteTiff(dir, bigEndian: false, width: 2, height: 1, bits: 8, channels: 1, photometric: 0, Uncompressed, predictor: 1, [[0, 200]]);

        TiffPictureReader.Read(path).Values.Should().Equal(255, 55);
    }

    [Theory]
    [InlineData("ccitt-g4.tiff")]
    [InlineData("cut-lzw.tiff")]
    [InlineData("bigtiff.tiff")]
    public void Tiff_reader_refuses_what_it_cannot_read(string fixture)
    {
        Action act = () => TiffPictureReader.Read(TestFileFactory.ImageFixturePath(fixture));

        string message = act.Should().Throw<Exception>().Which.Message;
        _output.WriteLine($"{fixture}: {message}");
    }

    [Fact]
    public void Sixteen_bits_of_a_png_are_read()
    {
        string path = TestFileFactory.ImageFixturePath("gray-16bit.png");

        PictureSamples picture = PictureReader.Png16(path);

        PictureReader.PngKind(path).Should().Be((16, 0));
        picture.Values.Should().Equal(Enumerable.Range(0, 64 * 48).Select(i => (ushort)(300 + ((i % 64) * 821) + ((i / 64) * 173))));
        PictureReader.Pixels(path).DifferenceFrom(picture).Should().BeInRange(0.01, 1, "the other decoder keeps eight bits of the same picture");
    }

    [Fact]
    public void Kinds_of_the_fixtures_are_read()
    {
        PictureReader.PngKind(TestFileFactory.ImageFixturePath("palette.png")).Should().Be((8, 3));
        PictureReader.PngKind(TestFileFactory.ImageFixturePath("half-transparent.png")).Should().Be((8, 6));
        PictureReader.WebpIsLossless(TestFileFactory.ImageFixturePath("lossless.webp")).Should().BeTrue();
        PictureReader.FrameCount(TestFileFactory.ImageFixturePath("photo.gif")).Should().Be(1);
        PictureReader.FrameCount(TestFileFactory.ImageFixturePath("animated.gif")).Should().Be(3);
        PictureReader.FrameCount(TestFileFactory.ImageFixturePath("animated.webp")).Should().Be(3);
        PictureReader.JpegSampling(TestFileFactory.ImageFixturePath("photo-tagged.jpg")).Should().Be("2x2 1x1 1x1");
        PictureReader.JpegSampling(TestFileFactory.ImageFixturePath("cmyk.jpg")).Split(' ').Should().HaveCount(4);
        PictureReader.DotsPerInch(TestFileFactory.ImageFixturePath("photo-tagged.jpg")).Should().Be((300, 300));
        PictureReader.DotsPerInch(TestFileFactory.ImageFixturePath("photo-tagged.tiff")).Should().Be((300, 300));
    }

    [Theory]
    [InlineData(75, 1858)]
    [InlineData(90, 736)]
    [InlineData(95, 369)]
    public void Quality_of_a_jpeg_shows_in_its_table(int quality, int sum)
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreatePhoto(path, 64, 48, seed: 1, quality);

        PictureReader.JpegTable(path, 0).Sum().Should().Be(sum);
    }

    [Fact]
    public void Brightness_and_colour_tables_are_told_apart()
    {
        string path = TestFileFactory.ImageFixturePath("photo-mixed-quality.jpg");
        using var dir = new TempDirectory();
        string at90 = Path.Combine(dir.Path, "90.jpg");
        string at60 = Path.Combine(dir.Path, "60.jpg");
        TestFileFactory.CreatePhoto(at90, 64, 48, seed: 1, quality: 90);
        TestFileFactory.CreatePhoto(at60, 64, 48, seed: 1, quality: 60);

        PictureReader.JpegTable(path, 0).Should().Equal(PictureReader.JpegTable(at90, 0));
        PictureReader.JpegTable(path, 1).Should().Equal(PictureReader.JpegTable(at60, 1));
    }

    // Header, strips of one row each, the lists that do not fit into a tag, tags.
    private static string WriteTiff(
        TempDirectory dir, bool bigEndian, uint width, uint height, uint bits, uint channels, uint photometric, uint compression, uint predictor, byte[][] strips)
    {
        const uint headerLength = 8;
        List<byte> body = [];
        uint[] offsets = new uint[strips.Length];
        for (int i = 0; i < strips.Length; i++)
        {
            offsets[i] = headerLength + (uint)body.Count;
            body.AddRange(strips[i]);
        }

        (uint Tag, uint[] Values)[] tags =
        [
            (256, [width]), (257, [height]), (258, [.. Enumerable.Repeat(bits, (int)channels)]), (259, [compression]), (262, [photometric]),
            (273, offsets), (277, [channels]), (278, [1]), (279, [.. strips.Select(strip => (uint)strip.Length)]), (317, [predictor]),
        ];
        List<byte> directory = [.. Number((uint)tags.Length, 2)];
        foreach ((uint tag, uint[] values) in tags)
        {
            bool isLong = tag is 273 or 279;
            byte[] value = [.. values.SelectMany(number => Number(number, isLong ? 4 : 2))];
            if (value.Length > 4)
            {
                uint at = headerLength + (uint)body.Count;
                body.AddRange(value);
                value = Number(at, 4);
            }

            directory.AddRange([.. Number(tag, 2), .. Number(isLong ? 4u : 3u, 2), .. Number((uint)values.Length, 4), .. value, .. new byte[4 - value.Length]]);
        }

        string path = Path.Combine(dir.Path, "hand-made.tiff");
        ReadOnlySpan<byte> order = bigEndian ? "MM"u8 : "II"u8;
        File.WriteAllBytes(path, [.. order, .. Number(42, 2), .. Number(headerLength + (uint)body.Count, 4), .. body, .. directory, 0, 0, 0, 0]);
        return path;

        byte[] Number(uint value, int size)
        {
            byte[] bytes = new byte[4];
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
                return bytes[(4 - size)..];
            }

            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            return bytes[..size];
        }
    }

    // Codes of nine bits, the highest bit first.
    private static byte[] Pack(params int[] codes)
    {
        string bits = string.Concat(codes.Select(code => Convert.ToString(code, 2).PadLeft(9, '0')));
        return [.. bits.Chunk(8).Select(eight => Convert.ToByte(new string(eight).PadRight(8, '0'), 2))];
    }
}
