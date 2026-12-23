using System.Text.RegularExpressions;
using System.Xml.Linq;
using FlowForge.Tests.Helpers;
using Xunit.Abstractions;

namespace FlowForge.Tests.Docs;

public partial class PackagesClaimTests
{
    private const string ReadmePath = "README.md";
    private const string NoticesPath = "THIRD-PARTY-NOTICES.md";
    private const string TestsProjectPath = "tests/FlowForge.Tests/FlowForge.Tests.csproj";
    private const string TestsFolder = "tests/FlowForge.Tests";

    private readonly ITestOutputHelper _output;

    public PackagesClaimTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Documented_packages_match_the_project_references()
    {
        string[] projects = Directory.EnumerateDirectories(RepoRoot.Combine("src"))
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.csproj"))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var references = projects
            .SelectMany(project => PackageReferences(project).Select(package => (Project: RelativePath(project), Package: package)))
            .ToList();
        var mismatches = new List<string>();

        string[] readme = File.ReadAllLines(RepoRoot.Combine(ReadmePath));
        List<(int Line, string Folder, List<(int Line, string Name)> Names)> rows = ProjectRows(readme);
        CompareList(NoticesPath, NoticesList(File.ReadAllLines(RepoRoot.Combine(NoticesPath)), mismatches), references, mismatches);
        CompareProjectRows(rows, references, mismatches);
        CompareTestRow(rows, mismatches);

        ClaimCheck.Report(_output, "packages", references.Count, projects.Length, mismatches);
    }

    // Every reference must be covered by a listed name, and every listed name must cover a reference.
    private static void CompareList(
        string document,
        (int AnchorLine, List<(int Line, string Name)> Names) list,
        List<(string Project, string Package)> references,
        List<string> mismatches)
    {
        foreach ((string project, string package) in references)
        {
            if (!list.Names.Exists(listed => Covers(listed.Name, package)))
            {
                mismatches.Add($"{document}:{list.AnchorLine}: {package} ({project}) is not covered by any listed name");
            }
        }

        foreach ((int line, string name) in list.Names)
        {
            if (!references.Exists(reference => Covers(name, reference.Package)))
            {
                mismatches.Add($"{document}:{line}: {name} matches no package reference it is listed for");
            }
        }
    }

    // A name covers itself and its dotted family; a name ending ".*" covers its prefix.
    private static bool Covers(string name, string package) =>
        name.EndsWith(".*", StringComparison.Ordinal)
            ? package.StartsWith(name[..^1], StringComparison.Ordinal)
            : string.Equals(package, name, StringComparison.Ordinal) || package.StartsWith(name + ".", StringComparison.Ordinal);

    // The notices' "- Name (licence)" lines after "Notable runtime dependencies:".
    private static (int AnchorLine, List<(int Line, string Name)> Names) NoticesList(string[] lines, List<string> mismatches)
    {
        var names = new List<(int Line, string Name)>();
        int anchor = Array.FindIndex(lines, l => l.Contains("Notable runtime dependencies:", StringComparison.Ordinal));
        if (anchor < 0)
        {
            mismatches.Add($"{NoticesPath}:1: no line contains 'Notable runtime dependencies:'");
            return (1, names);
        }

        int i = anchor + 1;
        while (i < lines.Length && string.IsNullOrWhiteSpace(lines[i]))
        {
            i++;
        }

        for (; i < lines.Length && lines[i].StartsWith("- ", StringComparison.Ordinal); i++)
        {
            string entry = lines[i][2..];
            int licence = entry.IndexOf(" (", StringComparison.Ordinal);
            names.Add((i + 1, (licence < 0 ? entry : entry[..licence]).Trim()));
        }

        return (anchor + 1, names);
    }

    // Every src/ project has a README row, and each row lists its own project's packages, no more and no fewer.
    private static void CompareProjectRows(
        List<(int Line, string Folder, List<(int Line, string Name)> Names)> rows,
        List<(string Project, string Package)> references,
        List<string> mismatches)
    {
        if (rows.Count == 0)
        {
            mismatches.Add($"{ReadmePath}:1: no table row starts with a backticked project folder");
            return;
        }

        ILookup<string, (string Project, string Package)> byFolder = references.ToLookup(r => r.Project[..r.Project.LastIndexOf('/')], StringComparer.Ordinal);
        foreach (string folder in byFolder.Select(g => g.Key).Where(f => !rows.Exists(r => string.Equals(r.Folder, f, StringComparison.Ordinal))))
        {
            mismatches.Add($"{ReadmePath}:{rows[0].Line}: the table has no row for {folder}");
        }

        foreach ((int line, string folder, List<(int Line, string Name)> names) in rows.Where(r => !string.Equals(r.Folder, TestsFolder, StringComparison.Ordinal)))
        {
            CompareList(ReadmePath, (line, names), byFolder[folder].ToList(), mismatches);
        }
    }

    // The test packages the README names must be references of the test project.
    private static void CompareTestRow(List<(int Line, string Folder, List<(int Line, string Name)> Names)> rows, List<string> mismatches)
    {
        var testPackages = PackageReferences(RepoRoot.Combine(TestsProjectPath.Split('/'))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = rows.Where(r => string.Equals(r.Folder, TestsFolder, StringComparison.Ordinal)).SelectMany(r => r.Names).ToList();
        if (named.Count == 0)
        {
            mismatches.Add($"{ReadmePath}:1: no table row names the packages of {TestsFolder}");
        }

        foreach ((int line, string name) in named.Where(n => !testPackages.Contains(n.Name)))
        {
            mismatches.Add($"{ReadmePath}:{line}: {name} is not a package reference of {TestsProjectPath}");
        }
    }

    // The README's "| `folder` | contents | `package`, … |" rows.
    private static List<(int Line, string Folder, List<(int Line, string Name)> Names)> ProjectRows(string[] readme)
    {
        var rows = new List<(int Line, string Folder, List<(int Line, string Name)> Names)>();
        for (int i = 0; i < readme.Length; i++)
        {
            string[] cells = readme[i].Split('|');
            Match folder = cells.Length == 5 ? BacktickedName().Match(cells[1].Trim()) : Match.Empty;
            if (folder.Success && (folder.Groups["name"].Value.StartsWith("src/", StringComparison.Ordinal) || folder.Groups["name"].Value.StartsWith("tests/", StringComparison.Ordinal)))
            {
                rows.Add((i + 1, folder.Groups["name"].Value, BacktickedName().Matches(cells[3]).Select(m => (i + 1, m.Groups["name"].Value)).ToList()));
            }
        }

        return rows;
    }

    private static IEnumerable<string> PackageReferences(string project) =>
        XDocument.Load(project).Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "PackageReference", StringComparison.Ordinal))
            .Select(e => (string?)e.Attribute("Include"))
            .OfType<string>()
            .ToList();

    private static string RelativePath(string path) => Path.GetRelativePath(RepoRoot.FullPath, path).Replace('\\', '/');

    [GeneratedRegex(@"`(?<name>[^`]+)`", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BacktickedName();
}
