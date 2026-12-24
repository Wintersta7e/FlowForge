namespace FlowForge.Core.Imaging;

/// <summary>What <see cref="ImageEngine.Watcher"/> is told about.</summary>
internal enum PictureMoment
{
    /// <summary>A picture's file is about to be read.</summary>
    Opening,

    /// <summary>The library is about to be called.</summary>
    LibraryCalled,

    /// <summary>The library is on its way through the pixels.</summary>
    LibraryAtWork,

    /// <summary>The new picture is in the staging folder and nowhere else.</summary>
    Staged,

    /// <summary>The picture is let go.</summary>
    Closed,
}
