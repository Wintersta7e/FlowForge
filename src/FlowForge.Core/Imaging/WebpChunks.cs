using System.Buffers.Binary;

namespace FlowForge.Core.Imaging;

/// <summary>Tells the two kinds of WebP apart, which the picture library does not.</summary>
internal static class WebpChunks
{
    /// <summary>True when the still picture of a WebP is stored without loss.</summary>
    internal static bool IsLossless(ReadOnlySpan<byte> file)
    {
        int at = 12;
        while (at + 8 <= file.Length)
        {
            ReadOnlySpan<byte> type = file.Slice(at, 4);
            if (type.SequenceEqual("VP8L"u8))
            {
                return true;
            }

            uint length = BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 4)..]);
            if (type.SequenceEqual("VP8 "u8) || length > file.Length - at - 8)
            {
                return false;
            }

            at += 8 + (int)length + (int)(length % 2);
        }

        return false;
    }
}
