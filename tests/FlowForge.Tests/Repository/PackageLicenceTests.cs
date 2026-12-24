using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Repository;

/// <summary>
/// Whoever passes a package on must pass its licence on too. Publishing copies the text a package brings, and for a
/// package that brings none the text <c>licenses/packages.props</c> names. These tests find a gap before a release does.
/// </summary>
public partial class PackageLicenceTests
{
    private const string ListPath = "licenses/packages.props";

    // The starter comes with the SDK. A restore does not list it, and an installed SDK holds it without its texts.
    private const string ProgramStarter = "Microsoft.NETCore.App.Host";

    // A program that brings .NET along holds this package. A restore without a platform does not list it either.
    private const string Runtime = "Microsoft.NETCore.App.Runtime";
    private const string NoticesPath = "THIRD-PARTY-NOTICES.md";

    private static readonly string[] Programs = ["FlowForge.UI", "FlowForge.CLI"];
    private static readonly string[] ShippedGroups = ["runtime", "native", "resource", "runtimeTargets"];

    private readonly ITestOutputHelper _output;

    public PackageLicenceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Every_shipped_package_has_a_licence_text()
    {
        var listed = ListedTexts().Where(text => text.IsLicence).SelectMany(text => text.Packages).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyDictionary<string, bool> shipped = ShippedPackages();

        string[] missing = shipped.Where(package => !package.Value && !listed.Contains(package.Key)).Select(package => package.Key).ToArray();

        _output.WriteLine($"[package licences] shipped={shipped.Count} own={shipped.Count(package => package.Value)} missing={missing.Length}");
        shipped.Should().NotBeEmpty();
        missing.Should().BeEmpty("a package that brings no licence needs its text in licenses/packages and a line in {0}", ListPath);
    }

    [Fact]
    public void Listed_packages_are_shipped_and_bring_no_licence_themselves()
    {
        IReadOnlyDictionary<string, bool> shipped = ShippedPackages();

        ListedTexts().Where(text => !text.IsTerms).SelectMany(text => text.Packages).Distinct(StringComparer.Ordinal)
            .Where(package => !string.Equals(package, ProgramStarter, StringComparison.Ordinal))
            .Where(package => !shipped.TryGetValue(package, out bool bringsLicence) || bringsLicence)
            .Should().BeEmpty("{0} is only for packages that need it", ListPath);
    }

    [Fact]
    public async Task Listed_texts_are_the_files_their_authors_published()
    {
        IReadOnlyList<ListedText> texts = ListedTexts();
        texts.Should().NotBeEmpty();
        foreach (ListedText text in texts)
        {
            text.Source.Should().StartWith("https://", "{0} came from somewhere", text.File);
            string path = RepoRoot.Combine(["licenses", .. text.File.Split('/')]);
            File.Exists(path).Should().BeTrue("{0} names {1}", ListPath, text.File);
            Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path)))
                .Should().Be(text.Sha256, "not a byte of {0} may change", text.File);
        }
    }

    [Fact]
    public void Every_text_in_the_folder_is_listed()
    {
        string root = RepoRoot.Combine("licenses");
        string folder = Path.Combine(root, "packages");
        IEnumerable<string> files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            : [];

        files.Except(ListedTexts().Select(text => text.File), StringComparer.Ordinal).Should().BeEmpty("nobody would publish them");
    }

    // Its own licence file says MIT for all of it. Microsoft's page about .NET on Windows says otherwise for two files.
    [Fact]
    public async Task Microsofts_terms_go_with_its_two_Windows_files()
    {
        ListedText terms = ListedTexts().Should().ContainSingle(text => text.IsTerms).Subject;
        terms.Packages.Should().Contain(Runtime + ".win-x64");
        (await File.ReadAllTextAsync(RepoRoot.Combine(["licenses", .. terms.File.Split('/')]))).Should().Contain(".NET Library License Terms");

        // The release's own text says it too, because people read that one before they download.
        foreach (string text in new[] { await File.ReadAllTextAsync(RepoRoot.Combine(NoticesPath)), await File.ReadAllTextAsync(RepoRoot.Combine("scripts", "release.sh")) })
        {
            text.Replace("\\`", "`", StringComparison.Ordinal).Should().ContainAll(
                "`coreclr.dll`",
                "`Microsoft.DiaSymReader.Native.amd64.dll`",
                "Whoever uses the Windows download accepts Microsoft's terms for these two files",
                $"`licenses/packages/{Runtime}.win-x64/{Path.GetFileName(terms.File)}`");
        }
    }

    [Fact]
    public async Task Notices_name_every_shipped_package_and_no_other()
    {
        string[] shipped = [.. ShippedPackages().Keys, ProgramStarter, Runtime + ".win-x64", Runtime + ".linux-x64"];
        var rows = (await File.ReadAllLinesAsync(RepoRoot.Combine(NoticesPath)))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length == 5 && cells[1].StartsWith('`'))
            .SelectMany(cells => BacktickedName().Matches(cells[1]).Select(name => (Name: name.Groups["name"].Value, Licence: cells[2], Holder: cells[3])))
            .ToList();

        _output.WriteLine($"[notices] shipped={shipped.Length} named={rows.Count}");
        shipped.Where(package => rows.Count(row => Names(row.Name, package)) != 1).Should().BeEmpty("{0} names each package once", NoticesPath);
        rows.Where(row => !Array.Exists(shipped, package => Names(row.Name, package))).Select(row => row.Name).Should().BeEmpty("these are not shipped");
        rows.Should().OnlyContain(row => row.Licence.Length > 0 && row.Holder.Length > 0);

        // "Name.*" stands for the packages of all platforms.
        static bool Names(string name, string package) => name.EndsWith(".*", StringComparison.Ordinal)
            ? package.StartsWith(name[..^1], StringComparison.Ordinal)
            : string.Equals(name, package, StringComparison.Ordinal);
    }

    // The file travels inside the downloads, where the folders of the repository are not. scripts/release.sh checks that
    // the files it names are there.
    [Fact]
    public async Task Notices_link_to_nothing_that_stays_behind()
    {
        string notices = await File.ReadAllTextAsync(RepoRoot.Combine(NoticesPath));
        LocalLink().Matches(notices).Select(match => match.Value).Should().BeEmpty();
    }

    [Fact]
    public void Both_programs_collect_the_texts()
    {
        foreach (string program in Programs)
        {
            XDocument.Load(RepoRoot.Combine("src", program, program + ".csproj")).Descendants("Import")
                .Select(import => ((string?)import.Attribute("Project"))?.Replace('\\', '/'))
                .Should().Contain("../../build/Licences.targets", "{0} is published too", program);
        }
    }

    private static IReadOnlyList<ListedText> ListedTexts() =>
        XDocument.Load(RepoRoot.Combine(ListPath.Split('/'))).Descendants()
            .Where(element => element.Name.LocalName is "PackageLicence" or "PackageNotice" or "PackageTerms")
            .Select(element => new ListedText(
                (string)element.Attribute("Include")!,
                element.Name.LocalName is "PackageLicence",
                element.Name.LocalName is "PackageTerms",
                ((string)element.Attribute("Packages")!).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                (string)element.Attribute("Source")!,
                (string)element.Attribute("Sha256")!))
            .ToList();

    // Each package that puts a file beside the programs, and whether it brings its licence. Third-party notices are none.
    private static IReadOnlyDictionary<string, bool> ShippedPackages()
    {
        var shipped = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string program in Programs)
        {
            using var assets = JsonDocument.Parse(File.ReadAllText(RepoRoot.Combine("src", program, "obj", "project.assets.json")));
            JsonElement libraries = assets.RootElement.GetProperty("libraries");
            foreach (JsonProperty package in assets.RootElement.GetProperty("targets").EnumerateObject().SelectMany(target => target.Value.EnumerateObject()))
            {
                if (package.Value.GetProperty("type").ValueEquals("package") && ShipsAFile(package.Value))
                {
                    shipped[package.Name.Split('/')[0]] = libraries.GetProperty(package.Name).GetProperty("files").EnumerateArray()
                        .Any(file => LicenceFile().IsMatch(file.GetString()!));
                }
            }
        }

        return shipped;
    }

    private static bool ShipsAFile(JsonElement package) =>
        ShippedGroups.Any(group => package.TryGetProperty(group, out JsonElement files)
            && files.EnumerateObject().Any(file => !file.Name.EndsWith("_._", StringComparison.Ordinal)));

    [GeneratedRegex(@"\]\((?!https://|#)[^)]*\)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LocalLink();

    [GeneratedRegex("`(?<name>[^`]+)`", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BacktickedName();

    // The same names build/Licences.targets looks for, in the package's top folder.
    [GeneratedRegex("^(LICEN|COPYING)[^/]*$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LicenceFile();

    private sealed record ListedText(string File, bool IsLicence, bool IsTerms, IReadOnlyList<string> Packages, string Source, string Sha256);
}
