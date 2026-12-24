namespace FlowForge.Core.Imaging;

/// <summary>How a picture gets its new size: it is scaled as a whole, then laid on the result.</summary>
/// <param name="ScaledWidth">The width of the whole picture after scaling.</param>
/// <param name="ScaledHeight">The height of the whole picture after scaling.</param>
/// <param name="Left">Where its left edge lies in the result: above 0 beside a bar, below 0 when that much is cut off.</param>
/// <param name="Top">The same for its upper edge.</param>
/// <param name="Width">The width of the result.</param>
/// <param name="Height">The height of the result.</param>
internal sealed record ResizePlan(int ScaledWidth, int ScaledHeight, int Left, int Top, int Width, int Height)
{
    /// <summary>True when a part of the picture is not in the result.</summary>
    public bool CutsOff => Width < ScaledWidth || Height < ScaledHeight;

    /// <summary>True when the result has bars.</summary>
    public bool HasBars => Width > ScaledWidth || Height > ScaledHeight;

    /// <summary>True when a picture of this size comes out as it was.</summary>
    public bool Keeps(int width, int height) => (ScaledWidth, ScaledHeight, Width, Height) == (width, height, width, height);
}
