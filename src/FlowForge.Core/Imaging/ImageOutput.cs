namespace FlowForge.Core.Imaging;

/// <summary>How a picture is written. What is left out follows the source.</summary>
internal sealed record ImageOutput(ImageFormat Format)
{
    // Some formats round a resolution on the way in, a PNG by at most 0.013.
    private const double SameDpi = 0.05;

    /// <summary>1 to 100, for JPEG and WebP; a WebP with a quality is always lossy.</summary>
    public int? Quality { get; init; }

    /// <summary>The zlib level of a PNG, 0 to 9.</summary>
    public int PngLevel { get; init; } = 6;

    /// <summary>Dots per inch.</summary>
    public int? Dpi { get; init; }

    /// <summary>The new size.</summary>
    public ResizePlan? Size { get; init; }

    /// <summary>
    /// True when the picture is all this already, so that writing it again could only cost it something. Never with a
    /// <see cref="Quality"/>: whoever sets one asks for the picture to be packed again.
    /// </summary>
    internal bool IsAlready(ImageHeader picture) =>
        Quality is null
        && Format == picture.Format
        && (Size is null || Size.Keeps(picture.Width, picture.Height))
        && (Dpi is not { } dpi || (picture.StatesDpi && Math.Abs(picture.HorizontalDpi - dpi) < SameDpi && Math.Abs(picture.VerticalDpi - dpi) < SameDpi));
}
