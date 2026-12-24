using FlowForge.Core.Nodes.Base;

namespace FlowForge.Core.Execution;

/// <summary>
/// Gives every path of one run a single form: links resolved, and each folder that several paths lead to always under
/// the first of them. So what the run notes about a file under one path is found under every other.
/// </summary>
/// <param name="identify">Tells what the disk calls a folder. A test puts its own in place.</param>
internal sealed class FolderMap(Func<string, FolderIdentity?>? identify = null)
{
    private readonly Func<string, FolderIdentity?> _identify = identify ?? FolderIdentity.Of;
    private readonly Dictionary<FolderIdentity, string> _firstPath = [];
    private readonly Dictionary<string, string> _known = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>The one form of <paramref name="path"/>. Throws <see cref="IOException"/> when its links cannot be resolved.</summary>
    public string Resolve(string path)
    {
        string resolved = PathGuard.ResolvePath(path);
        lock (_gate)
        {
            return OneFormOf(resolved);
        }
    }

    /// <summary><see cref="Resolve"/>, or null when the path's links cannot be resolved.</summary>
    public string? TryResolve(string path)
    {
        try
        {
            return Resolve(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="path"/> is <paramref name="folder"/> or lies below it, by whatever paths.
    /// </summary>
    public bool IsWithin(string path, string folder) => PathWithin(path, folder) is not null;

    /// <summary>
    /// What <paramref name="path"/> is called when it is reached through <paramref name="folder"/>; null when it is neither
    /// that folder nor below it. Each folder above the path is asked, since a mounted folder has other parents than the
    /// one it shows.
    /// </summary>
    public string? PathWithin(string path, string folder)
    {
        string wanted = Resolve(folder);
        string resolved = PathGuard.ResolvePath(path);
        lock (_gate)
        {
            for (string? current = resolved; current is not null; current = Path.GetDirectoryName(current))
            {
                if (IsSame(OneFormOf(current), wanted))
                {
                    return Path.Combine(folder, Path.GetRelativePath(current, resolved));
                }
            }
        }

        return null;
    }

    /// <summary>Names that differ only in letter case are one folder unless the disk tells them apart.</summary>
    private bool IsSame(string folder, string other) =>
        string.Equals(folder, other, StringComparison.Ordinal)
        || (string.Equals(folder, other, StringComparison.OrdinalIgnoreCase) && (_identify(folder) is null || _identify(other) is null));

    private string OneFormOf(string path)
    {
        if (_known.TryGetValue(path, out string? known))
        {
            return known;
        }

        string form = Path.GetDirectoryName(path) is { } parent ? Path.Combine(OneFormOf(parent), Path.GetFileName(path)) : path;
        if (_identify(path) is not { } identity)
        {
            // A file, or nothing yet: the run may still create a folder here.
            return form;
        }

        if (!_firstPath.TryGetValue(identity, out string? first))
        {
            first = form;
            _firstPath.Add(identity, first);
        }

        _known.Add(path, first);
        return first;
    }
}
