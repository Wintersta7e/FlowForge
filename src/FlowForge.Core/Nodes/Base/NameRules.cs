using System.Buffers;
using System.Globalization;
using FlowForge.Core.Models;

namespace FlowForge.Core.Nodes.Base;

/// <summary>
/// What a name a rename step made must be, on every system alike: Windows cannot save or open some names that other
/// systems take. A name the step left as it was is the user's own and valid where it lies.
/// </summary>
public static class NameRules
{
    /// <summary>What a dry run calls a folder or file that is named after data it does not read.</summary>
    internal const string Unknown = "unknown";

    private static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", .. Enumerable.Range(1, 9).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })],
        StringComparer.OrdinalIgnoreCase);

    // What Windows refuses in a name besides separators and control characters.
    private static readonly SearchValues<char> Forbidden = SearchValues.Create("<>:\"|?*");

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

        return PathOf(folder, parts);
    }

    /// <summary>
    /// The same for a job. While its name is a guess, a part that is refused may be another one in the run, so it is called
    /// unknown and the job goes on.
    /// </summary>
    internal static string Check(FileJob job, string folder, string oldName, string newName)
    {
        if (!job.NameIsGuess)
        {
            return Check(folder, oldName, newName);
        }

        string[] parts = newName.Split(Path.DirectorySeparatorChar);
        for (int i = 0; i < parts.Length; i++)
        {
            try
            {
                parts[i] = Checked(parts[i]);
            }
            catch (InvalidOperationException)
            {
                job.MayFailAtRun = true;
                parts[i] = i == parts.Length - 1 ? Unknown + Path.GetExtension(Trimmed(parts[i])) : Unknown;
            }
        }

        return PathOf(folder, parts);
    }

    private static string PathOf(string folder, string[] parts)
    {
        string path = Path.Combine([folder, .. parts]);
        PathGuard.EnsureWithinDirectory(path, folder);
        return path;
    }

    /// <summary>
    /// Text from outside the typed pattern, with <c>_</c> for each character Windows does not take in a name. A slash is
    /// part of the value and never starts a folder.
    /// </summary>
    public static string CleanValue(string value) =>
        string.Create(value.Length, value, (name, text) =>
        {
            for (int i = 0; i < text.Length; i++)
            {
                name[i] = text[i] is '/' or '\\' or < ' ' || Forbidden.Contains(text[i]) ? '_' : text[i];
            }
        });

    /// <summary>What is wrong with the characters of text a user typed into a name, in one sentence; null when nothing is.</summary>
    public static string? CheckCharacters(string typed)
    {
        if (typed.AsSpan().IndexOfAny(Forbidden) is >= 0 and int at)
        {
            return $"A name cannot contain \"{typed[at]}\". Windows does not allow < > : \" | ? *.";
        }

        return typed.Any(c => c < ' ') ? "A name cannot contain a tab, a line break or another control character." : null;
    }

    /// <summary>Whether a date format writes a time.</summary>
    public static bool HasTime(string format)
    {
        char quote = '\0';
        foreach (char letter in format)
        {
            if (quote != '\0')
            {
                quote = letter == quote ? '\0' : quote;
            }
            else if (letter is '\'' or '"')
            {
                quote = letter;
            }
            else if (letter is 'H' or 'h' or 'm' or 's' or 'f' or 't')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What is wrong with a date format, in one sentence; null when nothing is. .NET writes any letter it does not know
    /// into the date, and minutes where months were meant, so both are refused.
    /// </summary>
    public static string? CheckDateFormat(string format)
    {
        string unreadable = $"\"{format}\" is not a way to write a date. Write it like yyyy-MM-dd.";
        string? minutes = null;
        bool hasHour = false;
        bool hasPart = false;
        for (int i = 0; i < format.Length; i++)
        {
            char letter = format[i];
            if (letter is '\'' or '"')
            {
                i = format.IndexOf(letter, i + 1);
                if (i < 0)
                {
                    return unreadable;
                }
            }
            else if (char.IsLetter(letter))
            {
                int start = i;
                while (i + 1 < format.Length && format[i + 1] == letter)
                {
                    i++;
                }

                string part = format[start..(i + 1)];
                bool separatesTime = part is "T" && i + 1 < format.Length && format[i + 1] is 'H' or 'h';
                if (!separatesTime && !"yMdHhmsft".Contains(letter, StringComparison.Ordinal))
                {
                    return $"\"{part}\" is not part of a date. Use yyyy for the year, MM for the month and dd for the day.";
                }

                hasPart |= !separatesTime;
                hasHour |= letter is 'H' or 'h';
                minutes ??= letter is 'm' ? part : null;
            }
        }

        if (minutes is not null && !hasHour)
        {
            return $"\"{minutes}\" means minutes. Use MM for the month.";
        }

        try
        {
            return hasPart && DateText(DateTime.UnixEpoch, WithSeparator(format, '/')).Length > 0 ? null : unreadable;
        }
        catch (FormatException)
        {
            return unreadable;
        }
    }

    /// <summary>A date in the user's format, not cleaned yet. One letter means that part alone, not one of .NET's ready-made formats.</summary>
    public static string DateText(DateTime date, string format) =>
        date.ToString(format.Length == 1 ? $"%{format}" : format, CultureInfo.InvariantCulture);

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
