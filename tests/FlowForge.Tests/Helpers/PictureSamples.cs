namespace FlowForge.Tests.Helpers;

/// <summary>
/// The pixels of a picture as its file stores them: row by row, <paramref name="Channels"/> numbers per pixel
/// (grey, grey and alpha, red green blue, or those and alpha), each of <paramref name="BitsPerSample"/> bits.
/// </summary>
public sealed record PictureSamples(int Width, int Height, int Channels, int BitsPerSample, ushort[] Values)
{
    /// <summary>
    /// How far two pictures of one size are apart, on average, on a scale of 0 to 255: the larger of the difference
    /// in colour and the difference in transparency. The colour hidden under transparent pixels does not count.
    /// </summary>
    public double DifferenceFrom(PictureSamples other)
    {
        if ((Width, Height) != (other.Width, other.Height))
        {
            throw new ArgumentException($"{Width}x{Height} cannot be compared with {other.Width}x{other.Height}.", nameof(other));
        }

        double colour = 0;
        double transparency = 0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                (double red, double green, double blue, double alpha) = Visible(x, y);
                (double otherRed, double otherGreen, double otherBlue, double otherAlpha) = other.Visible(x, y);
                colour += Math.Abs(red - otherRed) + Math.Abs(green - otherGreen) + Math.Abs(blue - otherBlue);
                transparency += Math.Abs(alpha - otherAlpha);
            }
        }

        double pixels = (double)Width * Height;
        return Math.Max(colour / 3 / pixels, transparency / pixels);
    }

    /// <summary>The picture at half its width and height, each pixel the average of four.</summary>
    public PictureSamples Halved()
    {
        int width = Width / 2;
        int height = Height / 2;
        ushort[] halved = new ushort[width * height * Channels];
        for (int i = 0; i < halved.Length; i++)
        {
            int channel = i % Channels;
            int pixel = i / Channels;
            (int x, int y) = ((pixel % width) * 2, (pixel / width) * 2);
            int sum = At(x, y, channel) + At(x + 1, y, channel) + At(x, y + 1, channel) + At(x + 1, y + 1, channel);
            halved[i] = (ushort)((sum + 2) / 4);
        }

        return this with { Width = width, Height = height, Values = halved };
    }

    public ushort At(int x, int y, int channel) => Values[(((y * Width) + x) * Channels) + channel];

    // Colour and alpha from 0 to 255, the colour weighted by the alpha.
    private (double Red, double Green, double Blue, double Alpha) Visible(int x, int y)
    {
        double most = (1 << BitsPerSample) - 1;
        double alpha = Channels is 2 or 4 ? At(x, y, Channels - 1) / most : 1;
        double scale = 255 / most * alpha;
        bool grey = Channels < 3;
        return (At(x, y, 0) * scale, At(x, y, grey ? 0 : 1) * scale, At(x, y, grey ? 0 : 2) * scale, alpha * 255);
    }
}
