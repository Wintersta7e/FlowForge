namespace FlowForge.Core.Imaging;

/// <summary>Estimates the quality a JPEG was written with.</summary>
internal static class JpegQuality
{
    // The brightness table of the JPEG standard (ITU T.81, table K.1) in the zigzag order files store it in.
    private static readonly int[] Standard =
    [
        16, 11, 12, 14, 12, 10, 16, 14, 13, 14, 18, 17, 16, 19, 24, 40, 26, 24, 22, 22, 24, 49, 35, 37, 29, 40, 58, 51, 61, 60, 57, 51,
        56, 55, 64, 72, 92, 78, 64, 68, 87, 69, 55, 56, 80, 109, 81, 87, 95, 98, 103, 104, 103, 62, 77, 113, 121, 112, 100, 120, 92, 101, 103, 99,
    ];

    /// <summary>The quality, 1 to 100, whose scaled standard table is nearest to <paramref name="table"/>.</summary>
    internal static int Estimate(IReadOnlyList<int> table) => Enumerable.Range(1, 100).MinBy(quality => Distance(table, quality));

    private static int Distance(IReadOnlyList<int> table, int quality)
    {
        int scale = quality < 50 ? 5000 / quality : 200 - (2 * quality);
        int distance = 0;
        for (int i = 0; i < Standard.Length; i++)
        {
            distance += Math.Abs(table[i] - Math.Clamp(((Standard[i] * scale) + 50) / 100, 1, 255));
        }

        return distance;
    }
}
