using System.Text.RegularExpressions;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using Xunit.Abstractions;

namespace FlowForge.Tests.Docs;

/// <summary>
/// A picture in the README is a frame the tests render from the app, never a design render: the files in
/// <c>screenshots/</c>, the published frames and the pictures the README shows are the same set.
/// </summary>
public partial class ScreenshotClaimsTests
{
    private readonly ITestOutputHelper _output;

    public ScreenshotClaimsTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Readme_pictures_are_the_published_frames()
    {
        var published = VisualFrames.Published.Values.Select(file => $"screenshots/{file}").ToHashSet(StringComparer.Ordinal);
        var files = Directory.GetFiles(RepoRoot.Combine("screenshots"), "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(RepoRoot.FullPath, path).Replace('\\', '/'))
            .ToList();
        var mismatches = files.Where(file => !published.Contains(file)).Select(file => $"{file}:1: not a published frame").ToList();
        mismatches.AddRange(published.Except(files, StringComparer.Ordinal).Select(file => $"{file}:1: missing, run scripts/update-screenshots.sh"));

        // Badges come from the web; every other picture is a file of this repository.
        string[] lines = File.ReadAllLines(RepoRoot.Combine("README.md"));
        var shown = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < lines.Length; i++)
        {
            foreach (string source in PictureSource().Matches(lines[i]).Select(match => match.Groups["source"].Value))
            {
                if (source.StartsWith("https://", StringComparison.Ordinal))
                {
                    continue;
                }

                shown.Add(source);
                if (!published.Contains(source))
                {
                    mismatches.Add($"README.md:{i + 1}: {source} is not a published frame");
                }
            }
        }

        mismatches.AddRange(published.Except(shown, StringComparer.Ordinal).Select(file => $"README.md:1: does not show {file}"));
        ClaimCheck.Report(_output, "screenshots", files.Count + shown.Count, 2, mismatches);
    }

    // The source of a Markdown picture or of an HTML img tag.
    [GeneratedRegex(@"!\[[^\]]*\]\((?<source>[^)\s]+)|<img\s[^>]*?src=""(?<source>[^""]+)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PictureSource();
}
