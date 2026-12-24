namespace FlowForge.Tests.Imaging;

/// <summary>
/// Tests of what the picture library has once for the whole process: its memory, its log and its processor time.
/// They never run beside other tests, which use the same library.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Names an xUnit test collection.")]
public static class ImageLibraryCollection
{
    public const string Name = "Image library";
}
