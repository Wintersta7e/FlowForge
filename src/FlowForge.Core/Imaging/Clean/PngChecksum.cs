namespace FlowForge.Core.Imaging.Clean;

/// <summary>The checksum behind every chunk of a PNG, over its type and its data.</summary>
internal static class PngChecksum
{
    private static readonly uint[] Table = CreateTable();

    internal static uint Of(ReadOnlySpan<byte> typeAndData)
    {
        uint sum = uint.MaxValue;
        foreach (byte value in typeAndData)
        {
            sum = Table[(byte)(sum ^ value)] ^ (sum >> 8);
        }

        return ~sum;
    }

    private static uint[] CreateTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) == 0 ? value >> 1 : (value >> 1) ^ 0xEDB88320;
            }

            table[i] = value;
        }

        return table;
    }
}
