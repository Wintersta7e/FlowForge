using System.Globalization;
using FlowForge.Core.Imaging;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Pipeline;

namespace FlowForge.Core.Execution;

/// <summary>
/// Adds up the files a run may copy into its staging folder, as large as they were when found. An estimate: a filter
/// may still drop some of them, and a changed picture has another size than its original.
/// </summary>
internal sealed class StagingSpace
{
    /// <summary>
    /// What may become of a file each node hands on: how many changed pictures of it are staged at once, and whether it
    /// may reach an output unchanged. A later image step replaces the picture of the one before it, so only the last
    /// one on each way to an output counts.
    /// </summary>
    private readonly Dictionary<Guid, (long Pictures, bool Unchanged)> _ahead = [];

    private readonly IReadOnlyList<string> _replacedFolders;

    /// <summary>Resolved: the files already counted as a copy kept aside, which every reader shares.</summary>
    private readonly HashSet<string> _keptAside = new(StringComparer.Ordinal);

    /// <param name="order">Every node, each after the ones that feed it.</param>
    /// <param name="connections">The pipeline's connections.</param>
    /// <param name="imageSteps">The nodes that stage every file they change.</param>
    /// <param name="outputs">The pipeline's outputs.</param>
    /// <param name="replacedFolders">Resolved: the folders whose existing files the outputs may replace.</param>
    public StagingSpace(
        IReadOnlyList<Guid> order,
        IReadOnlyList<Connection> connections,
        IReadOnlySet<Guid> imageSteps,
        IReadOnlySet<Guid> outputs,
        IReadOnlyList<string> replacedFolders)
    {
        _replacedFolders = replacedFolders;
        ILookup<Guid, Guid> next = connections.ToLookup(c => c.FromNode, c => c.ToNode);
        foreach (Guid node in order.Reverse())
        {
            long pictures = 0;
            bool unchanged = outputs.Contains(node);
            foreach (Guid follower in next[node])
            {
                (long picturesAfter, bool unchangedAfter) = _ahead[follower];
                bool changes = imageSteps.Contains(follower);
                pictures += picturesAfter + (changes && unchangedAfter ? 1 : 0);
                unchanged |= !changes && unchangedAfter;
            }

            _ahead[node] = (pictures, unchanged);
        }
    }

    /// <summary>The bytes counted so far.</summary>
    public long Needed { get; private set; }

    public static bool IsImageStep(ITransformNode node) => node is ImageResizeNode or ImageConvertNode or ImageCompressNode;

    /// <summary>
    /// The free bytes on the drive that holds <paramref name="path"/>, asked of the nearest folder that exists; null when
    /// there is none. Throws what the system throws where it cannot tell, for a network path on Windows for example.
    /// </summary>
    public static long? Free(string path)
    {
        for (string? folder = Path.GetFullPath(path); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (Directory.Exists(folder))
            {
                return new DriveInfo(folder).AvailableFreeSpace;
            }
        }

        return null;
    }

    /// <summary>True when the system refused a write because the drive, or the user's share of it, is full.</summary>
    public static bool IsFull(Exception ex)
    {
        if (ex is not IOException)
        {
            return false;
        }

        // Windows: ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL, ERROR_DISK_QUOTA_EXCEEDED. Elsewhere .NET passes the
        // system's own number on: ENOSPC, then EDQUOT on Linux and on macOS.
        return OperatingSystem.IsWindows()
            ? (uint)ex.HResult is 0x80070070 or 0x80070027 or 0x8007050F
            : ex.HResult == 28 || ex.HResult == (OperatingSystem.IsMacOS() ? 69 : 122);
    }

    /// <summary>What a file that found no room says instead of the system's own words, which name a file nobody knows.</summary>
    public static string FullMessage(string? stagingRoot) =>
        $"The staging folder '{stagingRoot}' has no room left, so this file was not saved. Free some space on its drive and run again.";

    /// <summary>What a run says before its first step when the drive may be too small.</summary>
    public static string ShortMessage(long needed, long free, string stagingRoot)
    {
        (string neededText, string freeText) = Describe(needed, free);
        return $"This run may need up to {neededText} for working copies in the staging folder '{stagingRoot}', and its drive has {freeText} free. "
            + "The run goes on; a file that finds no room there fails and is not saved.";
    }

    /// <summary>
    /// The two numbers in the largest unit the needed one fills, the needed one rounded up and the free one down, so that
    /// they never read the same when there is too little room.
    /// </summary>
    public static (string Needed, string Free) Describe(long needed, long free)
    {
        (string unit, long bytes) = needed switch
        {
            >= 1L << 30 => ("GB", 1L << 30),
            >= 1L << 20 => ("MB", 1L << 20),
            _ => ("KB", 1L << 10),
        };
        string up = (Math.Ceiling(needed * 10m / bytes) / 10).ToString("0.#", CultureInfo.InvariantCulture);
        string down = (Math.Floor(free * 10m / bytes) / 10).ToString("0.#", CultureInfo.InvariantCulture);
        return ($"{up} {unit}", $"{down} {unit}");
    }

    /// <summary>Counts one file a source found; one whose size is not known counts nothing.</summary>
    public void Add(Guid source, string? resolvedPath, long? size)
    {
        if (size is not { } bytes)
        {
            return;
        }

        (long pictures, bool unchanged) = _ahead[source];
        if (bytes <= PreDecodeChecks.MaxFileSizeBytes)
        {
            Needed += pictures * bytes;
        }

        // An input that another file replaces is copied aside for whoever still has to deliver it as it is.
        if (unchanged
            && resolvedPath is not null
            && _replacedFolders.Any(folder => PathGuard.IsWithinResolvedDirectory(resolvedPath, folder))
            && _keptAside.Add(resolvedPath))
        {
            Needed += bytes;
        }
    }
}
