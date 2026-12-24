using System.IO.Enumeration;
using FlowForge.Core.Execution;

namespace FlowForge.Core.Nodes.Base;

internal static class PathGuard
{
    private const int MaxLinkReplacements = 40;

    /// <summary>
    /// Throws if <paramref name="candidatePath"/> resolves outside <paramref name="allowedRoot"/>.
    /// </summary>
    public static void EnsureWithinDirectory(string candidatePath, string allowedRoot)
    {
        string resolvedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        string resolvedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRoot));

        if (!IsWithinResolvedDirectory(resolvedCandidate, resolvedRoot))
        {
            throw new InvalidOperationException(
                $"Path traversal blocked: '{candidatePath}' resolves outside '{allowedRoot}'.");
        }
    }

    /// <summary>
    /// Predicate form of the containment check operating on already-resolved paths
    /// (avoid re-running <see cref="Path.GetFullPath(string)"/> per file in a loop).
    /// </summary>
    public static bool IsWithinResolvedDirectory(string resolvedCandidate, string resolvedRoot)
    {
        string rootPrefix = NormalizedRootPrefix(resolvedRoot);
        return resolvedCandidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
            || resolvedCandidate.Equals(resolvedRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <paramref name="path"/> relative to <paramref name="root"/>: empty when they are one folder, null when the path is
    /// outside. Compares the text of both, by the letter case rule of the system, and looks at no link.
    /// </summary>
    public static string? RelativeWithin(string path, string root)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative switch
        {
            "." => string.Empty,
            ".." => null,
            _ => Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? null : relative,
        };
    }

    /// <summary>
    /// Returns a root path with exactly one trailing separator, suitable for
    /// use as the prefix in a <c>StartsWith</c> containment check.
    /// <see cref="Path.TrimEndingDirectorySeparator(string)"/> preserves the
    /// separator at the root of a path (so drive roots like <c>C:\</c> and
    /// UNC shares like <c>\\server\share\</c> keep it); appending another
    /// would yield <c>C:\\</c> and reject every child.
    /// </summary>
    public static string NormalizedRootPrefix(string resolvedRoot)
    {
        if (!string.IsNullOrEmpty(resolvedRoot) && resolvedRoot[^1] == Path.DirectorySeparatorChar)
        {
            return resolvedRoot;
        }

        return resolvedRoot + Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// True when <paramref name="entry"/> is a symbolic link or a junction. Cloud placeholders and
    /// other reparse points are not links. The attribute is read first, so the link target is read
    /// only for reparse points; a path that does not exist is not a link.
    /// </summary>
    public static bool IsLink(FileSystemInfo entry)
    {
        return (entry.Attributes & FileAttributes.ReparsePoint) != FileAttributes.None && entry.LinkTarget != null;
    }

    /// <summary>
    /// The absolute form of <paramref name="path"/> with every existing linked component replaced by its final
    /// target. Two paths can name one file only when these are equal ignoring case. Throws
    /// <see cref="IOException"/> on a link loop.
    /// </summary>
    public static string ResolvePath(string path) =>
        ResolveLinks(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));

    /// <summary><see cref="ResolvePath"/>, or null when the path's links cannot be resolved.</summary>
    public static string? TryResolvePath(string path)
    {
        try
        {
            return ResolvePath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when both paths name one file: equal once made absolute and resolved through links, the same name in one
    /// folder that two paths lead to (<see cref="FolderIdentity"/>), or equal
    /// but for letter case with no differing component present under both spellings. The case check
    /// exists because a case-insensitive folder resolves <c>photo.JPG</c> and <c>photo.jpg</c> to one
    /// file: converting it to <c>.jpg</c> replaces the file itself, and an exact-match delete check would
    /// then delete the result. Hard links are not detected. Exceptions propagate to the caller.
    /// </summary>
    public static bool IsSameFile(string currentPath, string candidatePath)
    {
        string current = ResolvePath(currentPath);
        string candidate = ResolvePath(candidatePath);
        if (string.Equals(current, candidate, StringComparison.Ordinal))
        {
            return true;
        }

        if (IsOneFolderTwice(current, candidate))
        {
            candidate = Path.Combine(Path.GetDirectoryName(current)!, Path.GetFileName(candidate));
            if (string.Equals(current, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (!string.Equals(current, candidate, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(current) || !File.Exists(candidate))
        {
            return false;
        }

        // Equal but for letter case: one file unless some differing component exists under both spellings.
        string root = Path.GetPathRoot(candidate) ?? string.Empty;
        string[] a = current[root.Length..].Split(Path.DirectorySeparatorChar);
        string[] b = candidate[root.Length..].Split(Path.DirectorySeparatorChar);
        for (int i = 0; i < b.Length; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
            {
                string parent = Path.Combine([root, .. b[..i]]);
                if (HasExactEntry(parent, a[i]) && HasExactEntry(parent, b[i]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Whether two paths that may name one file reach it through one folder under two paths. The file must also look the
    /// same from both sides: a disk may give two folders one identity by mistake.
    /// </summary>
    private static bool IsOneFolderTwice(string path, string other) =>
        string.Equals(Path.GetFileName(path), Path.GetFileName(other), StringComparison.OrdinalIgnoreCase)
        && !string.Equals(path, other, StringComparison.OrdinalIgnoreCase)
        && Path.GetDirectoryName(path) is { } folder
        && Path.GetDirectoryName(other) is { } otherFolder
        && FolderIdentity.Of(folder) is { } identity
        && identity == FolderIdentity.Of(otherFolder)
        && (File.Exists(path), File.GetLastWriteTimeUtc(path)) == (File.Exists(other), File.GetLastWriteTimeUtc(other));

    /// <summary>
    /// <see cref="IsSameFile"/>, except that a path whose links cannot be resolved counts as the same file:
    /// a doubtful delete or overwrite is avoided rather than risked.
    /// </summary>
    public static bool MayBeSameFile(string path, string other)
    {
        try
        {
            return IsSameFile(path, other);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Replaces the first linked component of <paramref name="fullPath"/> with the link's final target,
    /// and repeats until no existing component is a link.
    /// </summary>
    private static string ResolveLinks(string fullPath)
    {
        string path = fullPath;
        for (int replacements = 0; replacements < MaxLinkReplacements; replacements++)
        {
            string? next = ReplaceFirstLink(path);
            if (next == null)
            {
                return path;
            }

            path = next;
        }

        throw new IOException($"More than {MaxLinkReplacements} links while resolving '{fullPath}'.");
    }

    /// <summary>
    /// Returns <paramref name="path"/> with its first linked component replaced by that link's final
    /// target, or null when the walk reaches a component that does not exist or the end of the path.
    /// </summary>
    private static string? ReplaceFirstLink(string path)
    {
        string root = Path.GetPathRoot(path) ?? string.Empty;
        string[] components = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        string prefix = root;
        for (int i = 0; i < components.Length; i++)
        {
            prefix = Path.Combine(prefix, components[i]);
            var directory = new DirectoryInfo(prefix);
            FileSystemInfo entry = directory.Exists ? directory : new FileInfo(prefix);
            if (!entry.Exists)
            {
                return null;
            }

            if (IsLink(entry))
            {
                FileSystemInfo? target = entry.ResolveLinkTarget(returnFinalTarget: true);
                return target == null ? null : Path.Combine([target.FullName, .. components[(i + 1)..]]);
            }
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="directory"/> holds an entry named exactly <paramref name="name"/>. No
    /// enumeration pattern is used, so wildcard characters in the name need no escaping.
    /// </summary>
    private static bool HasExactEntry(string directory, string name)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
        };

        return new FileSystemEnumerable<bool>(directory, static (ref FileSystemEntry _) => true, options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => e.FileName.Equals(name.AsSpan(), StringComparison.Ordinal),
        }.Any();
    }
}
