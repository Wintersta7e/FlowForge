namespace FlowForge.Core.Imaging;

/// <summary>What a picture of another shape than the wanted size becomes.</summary>
internal enum ResizeMode
{
    /// <summary>Shrunk until it fits inside; never enlarged.</summary>
    Max,

    /// <summary>Shrunk as long as it still covers the size; never enlarged.</summary>
    Min,

    /// <summary>Scaled until it covers the size; what stands out is cut off evenly.</summary>
    Crop,

    /// <summary>Scaled until it fits inside, with bars beside it.</summary>
    Pad,

    /// <summary>Scaled to exactly the size, whatever becomes of its shape.</summary>
    Stretch,
}
