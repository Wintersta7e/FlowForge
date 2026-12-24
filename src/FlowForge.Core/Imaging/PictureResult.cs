namespace FlowForge.Core.Imaging;

/// <summary>What an image step made of a picture it did not refuse.</summary>
/// <param name="Length">The size of the resulting file in bytes.</param>
/// <param name="Unchanged">True when the picture needed no change, so the job kept the file it had.</param>
internal readonly record struct PictureResult(long Length, bool Unchanged);
