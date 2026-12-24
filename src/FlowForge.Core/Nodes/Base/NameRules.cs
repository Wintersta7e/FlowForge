namespace FlowForge.Core.Nodes.Base;

/// <summary>
/// What a name a rename step made must be, on every system alike: Windows cannot save or open some names that other
/// systems take. A name the step left as it was is the user's own and valid where it lies.
/// </summary>
public static class NameRules
{
    private static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", .. Enumerable.Range(1, 9).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The path of a file renamed from <paramref name="oldName"/> to <paramref name="newName"/> in
    /// <paramref name="folder"/>. Each separator in the new name starts a folder; dots and spaces at the end of a part go,
    /// as Windows drops them. Throws <see cref="InvalidOperationException"/> when a part is then empty or reserved.
    /// </summary>
    public static string Check(string folder, string oldName, string newName)
    {
        string[] parts = newName.Split(Path.DirectorySeparatorChar);
        if (parts.Length > 1 || !string.Equals(newName, oldName, StringComparison.Ordinal))
        {
            parts = [.. parts.Select(Checked)];
        }

        string path = Path.Combine([folder, .. parts]);
        PathGuard.EnsureWithinDirectory(path, folder);
        return path;
    }

    /// <summary>Text from outside the typed pattern, in which a slash is part of the value and never starts a folder.</summary>
    public static string WithoutSeparators(string value) => value.Replace('/', '_').Replace('\\', '_');

    /// <summary>Whether text a user typed holds a separator, which <c>/</c> and <c>\</c> are on every system.</summary>
    public static bool HasSeparator(string typed) => typed.AsSpan().ContainsAny('/', '\\');

    /// <summary>Text a user typed, with every separator in it replaced by <paramref name="separator"/>.</summary>
    public static string WithSeparator(string typed, char separator) => typed.Replace('/', separator).Replace('\\', separator);

    /// <summary>A part of a name as Windows keeps it.</summary>
    public static string Trimmed(string part) => part.TrimEnd('.', ' ');

    private static string Checked(string part)
    {
        string name = Trimmed(part);
        if (name.Length == 0)
        {
            throw new InvalidOperationException("The new name is empty.");
        }

        string start = name.Split('.')[0].TrimEnd(' ');
        return Reserved.Contains(start) ? throw new InvalidOperationException($"Windows reserves the name \"{start}\". Choose another name.") : name;
    }
}
