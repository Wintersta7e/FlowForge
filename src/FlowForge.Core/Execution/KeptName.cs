namespace FlowForge.Core.Execution;

/// <summary>
/// The second name an input has while files trade names: its own name, 32 hex digits and <c>.kept</c>. A run that was
/// killed leaves it behind, and then it may be the only name of the original.
/// </summary>
internal static class KeptName
{
    private const string Ending = ".kept";
    private const int Digits = 32;

    /// <summary>A new second name beside <paramref name="path"/>.</summary>
    public static string Beside(string path) => $"{path}.{Guid.NewGuid():N}{Ending}";

    /// <summary>Whether a run gave the file at <paramref name="path"/> this name.</summary>
    public static bool Is(string path)
    {
        ReadOnlySpan<char> name = Path.GetFileName(path.AsSpan());
        if (!name.EndsWith(Ending, StringComparison.Ordinal))
        {
            return false;
        }

        name = name[..^Ending.Length];
        return name.Length > Digits + 1 && name[^(Digits + 1)] == '.' && Guid.TryParseExact(name[^Digits..], "N", out _);
    }
}
