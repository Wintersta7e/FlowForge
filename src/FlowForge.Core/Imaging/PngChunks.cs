using System.Buffers.Binary;

namespace FlowForge.Core.Imaging;

/// <summary>What the chunks of a PNG say that the picture library does not.</summary>
/// <param name="Frames">How many pictures the file holds: those an animated PNG plays, and one more it only shows where nothing moves.</param>
/// <param name="Complete">True when every chunk up to the closing <c>IEND</c> is there.</param>
/// <param name="Palette">True when the colours are listed in a palette.</param>
/// <param name="StatesResolution">True when the file gives a number of pixels per metre.</param>
internal sealed record PngChunks(long Frames, bool Complete, bool Palette, bool StatesResolution)
{
    internal static PngChunks Read(ReadOnlySpan<byte> file)
    {
        var found = new PngChunks(Frames: 1, Complete: false, Palette: false, StatesResolution: false);
        bool pixels = false;
        bool animated = false;
        bool inFrame = false;
        int at = 8;
        while (at + 12 <= file.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(file[at..]);
            if (length > file.Length - at - 12)
            {
                break;
            }

            ReadOnlySpan<byte> type = file.Slice(at + 4, 4);
            ReadOnlySpan<byte> data = file.Slice(at + 8, (int)length);
            if (type.SequenceEqual("IEND"u8))
            {
                return found with { Complete = true };
            }

            if (type.SequenceEqual("IDAT"u8))
            {
                // Without a frame begun before it, this picture is none of those the file says it plays.
                if (!pixels && animated && !inFrame)
                {
                    found = found with { Frames = found.Frames + 1 };
                }

                pixels = true;
            }
            else if (type.SequenceEqual("fcTL"u8))
            {
                inFrame = true;
            }
            else if (type.SequenceEqual("IHDR"u8) && data.Length >= 10)
            {
                found = found with { Palette = data[9] == 3 };
            }
            else if (type.SequenceEqual("acTL"u8) && !pixels && data.Length >= 4)
            {
                animated = true;
                found = found with { Frames = BinaryPrimitives.ReadUInt32BigEndian(data) };
            }
            else if (type.SequenceEqual("pHYs"u8) && data.Length >= 9)
            {
                found = found with { StatesResolution = data[8] == 1 };
            }

            at += 12 + (int)length;
        }

        return found;
    }
}
