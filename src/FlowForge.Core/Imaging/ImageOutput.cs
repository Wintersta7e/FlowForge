namespace FlowForge.Core.Imaging;

/// <summary>How a picture is written. What is left out follows the source.</summary>
internal sealed record ImageOutput(ImageFormat Format)
{
    /// <summary>1 to 100, for JPEG and WebP; a WebP with a quality is always lossy.</summary>
    public int? Quality { get; init; }

    /// <summary>The zlib level of a PNG, 0 to 9.</summary>
    public int PngLevel { get; init; } = 6;

    /// <summary>Dots per inch.</summary>
    public int? Dpi { get; init; }

    /// <summary>The new size.</summary>
    public ResizePlan? Size { get; init; }
}
