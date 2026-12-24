namespace FlowForge.Tests.Helpers;

/// <summary>Healthy fixtures, broken in the ways files break. Each returns the bytes of the broken file.</summary>
public static class DamagedPictures
{
    public static byte[] Fixture(string name) => File.ReadAllBytes(TestFileFactory.ImageFixturePath(name));

    /// <summary>The first <paramref name="percent"/> of a file.</summary>
    public static byte[] Cut(string fixture, int percent = 60)
    {
        byte[] file = Fixture(fixture);
        return file[..(file.Length * percent / 100)];
    }

    /// <summary>A JPEG that lost its end and got a new end mark, as a repair tool leaves it.</summary>
    public static byte[] JpegCutAndClosed(string fixture, int lostBytes) => [.. Fixture(fixture)[..^lostBytes], 0xFF, 0xD9];

    /// <summary>A PNG with every pixel, without the closing chunk.</summary>
    public static byte[] PngWithoutEnd(string fixture) => Fixture(fixture)[..^12];

    /// <summary>A file with <paramref name="count"/> bytes overwritten, the first at the <paramref name="at"/>th.</summary>
    public static byte[] Overwritten(string fixture, int at, int count, byte value = 0xFF)
    {
        byte[] file = Fixture(fixture);
        file.AsSpan(at, count).Fill(value);
        return file;
    }

    /// <summary>A fax page whose data is all zeros, which its decoder answers with a warning and white rows.</summary>
    public static byte[] FaxWithoutDots(ushort compression)
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "fax.tiff");
        TestFileFactory.CreateFaxTiff(path, compression, tiled: false);
        return File.ReadAllBytes(path);
    }

    /// <summary>A little-endian TIFF whose tag <paramref name="tag"/> holds another short number.</summary>
    public static byte[] TiffWithTag(string fixture, ushort tag, ushort value)
    {
        byte[] file = Fixture(fixture);
        int directory = BitConverter.ToInt32(file, 4);
        int entry = Enumerable.Range(0, BitConverter.ToUInt16(file, directory))
            .Select(i => directory + 2 + (12 * i))
            .First(at => BitConverter.ToUInt16(file, at) == tag);
        BitConverter.GetBytes(value).CopyTo(file, entry + 8);
        return file;
    }
}
