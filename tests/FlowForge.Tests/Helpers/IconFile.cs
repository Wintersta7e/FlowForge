using System.Buffers.Binary;
using Avalonia.Media;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// One picture of a Windows <c>.ico</c> file: the size the file's list gives it, and its own content, which is a whole
/// PNG file or a bitmap without its file header.
/// </summary>
internal sealed record IconFile(int ListedSize, byte[] Content)
{
    private const int BitmapHeader = 40;

    public bool IsPng => Content is [0x89, (byte)'P', (byte)'N', (byte)'G', ..];

    /// <summary>Width and height the picture itself states; a bitmap counts its mask as a second half of the height.</summary>
    public (int Width, int Height) OwnSize => IsPng
        ? (BinaryPrimitives.ReadInt32BigEndian(Content.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(Content.AsSpan(20)))
        : (BinaryPrimitives.ReadInt32LittleEndian(Content.AsSpan(4)), BinaryPrimitives.ReadInt32LittleEndian(Content.AsSpan(8)) / 2);

    /// <summary>The pictures in the order of the file.</summary>
    public static List<IconFile> Read(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(4));
        return Enumerable.Range(0, count).Select(index =>
        {
            ReadOnlySpan<byte> entry = file.AsSpan(6 + (16 * index), 16);
            int length = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
            int start = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);

            // One byte cannot hold 256, so 0 stands for it.
            return new IconFile(entry[0] == 0 ? 256 : entry[0], file[start..(start + length)]);
        }).ToList();
    }

    /// <summary>The pixels of a bitmap with 32 bits each, from the top left; the file keeps its rows bottom first.</summary>
    public List<Color> BitmapPixels()
    {
        (int width, int height) = OwnSize;
        return Enumerable.Range(0, width * height).Select(index =>
        {
            ReadOnlySpan<byte> pixel = Content.AsSpan(BitmapHeader + (4 * (((height - 1 - (index / width)) * width) + (index % width))), 4);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }).ToList();
    }
}
