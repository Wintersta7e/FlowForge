namespace FlowForge.Core.Imaging;

/// <summary>What is known of a picture before its pixels are read.</summary>
internal sealed record ImageHeader(ImageFormat Format, int Width, int Height)
{
    public bool HasTransparency { get; init; }

    public bool SixteenBits { get; init; }

    /// <summary>Four printing inks instead of red, green and blue.</summary>
    public bool Cmyk { get; init; }

    /// <summary>False when the file gives no resolution.</summary>
    public bool StatesDpi { get; init; }

    /// <summary>Dots per inch, 96 when the file gives none.</summary>
    public double HorizontalDpi { get; init; }

    public double VerticalDpi { get; init; }

    /// <summary>The estimated quality of a JPEG; null for the other formats.</summary>
    public int? JpegQuality { get; init; }

    /// <summary>True for a JPEG that keeps colours at half its width and height or less (4:2:0).</summary>
    public bool HalvedColours { get; init; }

    /// <summary>True for a PNG that lists its colours in a palette.</summary>
    public bool Palette { get; init; }

    /// <summary>True for a format that kept every pixel exactly: PNG, GIF and lossless WebP. TIFF does not count.</summary>
    public bool WorthLosslessWebp { get; init; }
}
