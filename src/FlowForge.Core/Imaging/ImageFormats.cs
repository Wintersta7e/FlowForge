namespace FlowForge.Core.Imaging;

/// <summary>
/// The one list of picture formats: how a file of each is recognised, what it is named, and which step may write it.
/// Option lists, checks and every sentence that names formats read from here.
/// </summary>
public static class ImageFormats
{
    // In the order the choices are shown. A format without a word for the 'format' setting is written only when the
    // file already has it, which Resize does for every format.
    private static readonly Row[] Table =
    [
        new(ImageFormat.Jpeg, "JPG", ["jpg", "jpeg"], ["jpg", "jpeg", "jfif"], ".jpg", CompressWrites: true, Cleans: true, [[0xFF, 0xD8, 0xFF]]),
        new(ImageFormat.Png, "PNG", ["png"], ["png"], ".png", CompressWrites: true, Cleans: true, [[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]]),

        // "RIFF", four bytes of length, "WEBP".
        new(ImageFormat.WebP, "WebP", ["webp"], ["webp"], ".webp", CompressWrites: true, Cleans: true, [[0x52, 0x49, 0x46, 0x46, null, null, null, null, 0x57, 0x45, 0x42, 0x50]]),

        // Either byte order, each as plain TIFF and as BigTIFF.
        new(
            ImageFormat.Tiff,
            "TIFF",
            ["tiff"],
            ["tif", "tiff"],
            ".tiff",
            CompressWrites: false,
            Cleans: false,
            [[0x49, 0x49, 0x2A, 0x00], [0x4D, 0x4D, 0x00, 0x2A], [0x49, 0x49, 0x2B, 0x00], [0x4D, 0x4D, 0x00, 0x2B]]),

        // "GIF87a" and "GIF89a".
        new(ImageFormat.Gif, "GIF", [], ["gif"], ".gif", CompressWrites: false, Cleans: false, [[0x47, 0x49, 0x46, 0x38, 0x37, 0x61], [0x47, 0x49, 0x46, 0x38, 0x39, 0x61]]),
    ];

    // Pictures no step can open, told by their name so that a dry run can say so.
    private static readonly (string[] Extensions, string Reason)[] Unreadable =
    [
        (["heic", "heif"], "HEIC photos cannot be opened; export them as JPEG first."),
        (["bmp", "dib"], "BMP pictures cannot be opened; save them as PNG first."),
    ];

    /// <summary>The words Image Convert takes as its format.</summary>
    public static IReadOnlyList<string> ConvertTargets { get; } = Table.SelectMany(row => row.Words).ToArray();

    /// <summary>The words Image Compress takes as its format.</summary>
    public static IReadOnlyList<string> CompressTargets { get; } = Table.Where(row => row.CompressWrites).SelectMany(row => row.Words).ToArray();

    /// <summary>The formats Image Convert writes, each once, by the ending its files get.</summary>
    public static IReadOnlyList<string> ConvertFormats { get; } =
        Table.Where(row => row.Words.Length > 0).Select(row => row.Canonical.TrimStart('.')).ToArray();

    /// <summary>The file name endings of the pictures Image Compress can write without a format of its own.</summary>
    internal static IReadOnlyList<string> CompressExtensions { get; } = Table.Where(row => row.CompressWrites).SelectMany(row => row.Extensions).ToArray();

    /// <summary>The file name endings of every picture Image Resize can write.</summary>
    internal static IReadOnlyList<string> ResizeExtensions { get; } = Table.SelectMany(row => row.Extensions).ToArray();

    /// <summary>True when a file is a picture by its name, whether or not a step here can open it.</summary>
    public static bool IsPictureName(string path) =>
        ByExtension(Path.GetExtension(path)) is not null || WhyUnreadable(path) is not null;

    /// <summary>The format of a file name ending, with or without its dot, in any letter case; null when no step opens it.</summary>
    internal static ImageFormat? ByExtension(string extension) =>
        Array.Find(Table, row => Holds(row.Extensions, extension.TrimStart('.')))?.Format;

    /// <summary>The format the first bytes of a file say, whatever it is called; null when no step opens it.</summary>
    internal static ImageFormat? Sniff(ReadOnlySpan<byte> start)
    {
        foreach (Row row in Table)
        {
            foreach (byte?[] signature in row.Signatures)
            {
                if (StartsWith(start, signature))
                {
                    return row.Format;
                }
            }
        }

        return null;
    }

    /// <summary>The format Image Convert writes for a word of its setting; null when the word is not on its list.</summary>
    internal static ImageFormat? ConvertTarget(string word) => Array.Find(Table, row => Holds(row.Words, word))?.Format;

    /// <summary>The format Image Compress writes for a word of its setting; null when the word is not on its list.</summary>
    internal static ImageFormat? CompressTarget(string word) => Array.Find(Table, row => row.CompressWrites && Holds(row.Words, word))?.Format;

    /// <summary>The format Image Compress writes for a file it gets no format for; null when it cannot.</summary>
    internal static ImageFormat? CompressTargetOf(string extension) =>
        Array.Find(Table, row => row.CompressWrites && Holds(row.Extensions, extension.TrimStart('.')))?.Format;

    /// <summary>The format Image Resize writes for a file's ending, which is every format it can open; null when it cannot.</summary>
    internal static ImageFormat? ResizeTarget(string extension) => ByExtension(extension);

    /// <summary>True for a format Remove Metadata can take apart; false too for a file that is no picture.</summary>
    internal static bool CanClean(ImageFormat? format) => Array.Exists(Table, row => row.Cleans && row.Format == format);

    /// <summary>The formats Remove Metadata can take apart, as a sentence names them.</summary>
    internal static IReadOnlyList<string> CleanNames { get; } = Table.Where(row => row.Cleans).Select(row => row.Name).ToArray();

    /// <summary>The formats a step can open, as a sentence names them.</summary>
    internal static IReadOnlyList<string> Names { get; } = Table.Select(row => row.Name).ToArray();

    /// <summary>The format as a sentence names it.</summary>
    internal static string NameOf(ImageFormat format) => Array.Find(Table, row => row.Format == format)!.Name;

    /// <summary>The ending, dot included, a file written in this format gets.</summary>
    internal static string ExtensionOf(ImageFormat format) => Array.Find(Table, row => row.Format == format)!.Canonical;

    /// <summary>What to tell someone whose file no step can open, by its name; null when the name gives no reason.</summary>
    internal static string? WhyUnreadable(string path) =>
        Array.Find(Unreadable, entry => Holds(entry.Extensions, Path.GetExtension(path).TrimStart('.'))).Reason;

    /// <summary>Words as a sentence lists them: "jpg, png or webp".</summary>
    internal static string OneOf(IReadOnlyList<string> words) => $"{string.Join(", ", words.SkipLast(1))} or {words[^1]}";

    private static bool Holds(string[] words, string word) => words.Contains(word, StringComparer.OrdinalIgnoreCase);

    private static bool StartsWith(ReadOnlySpan<byte> start, byte?[] signature)
    {
        if (start.Length < signature.Length)
        {
            return false;
        }

        for (int i = 0; i < signature.Length; i++)
        {
            if (signature[i] is { } expected && start[i] != expected)
            {
                return false;
            }
        }

        return true;
    }

    // Name: what a sentence calls it. Words: what the 'format' setting takes. Cleans: Remove Metadata knows its parts.
    // Signatures: the first bytes, null where any byte may stand.
    private sealed record Row(ImageFormat Format, string Name, string[] Words, string[] Extensions, string Canonical, bool CompressWrites, bool Cleans, byte?[][] Signatures);
}
