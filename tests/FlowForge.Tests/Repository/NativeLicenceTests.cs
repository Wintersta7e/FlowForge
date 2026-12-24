using System.Text.Json;
using System.Xml.Linq;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Repository;

/// <summary>
/// Some parts of the picture library's file may be passed on only with a way to their sources.
/// <c>licenses/native-components.json</c> lists those parts, and a release fetches the sources by it, so it must say
/// what the restored package itself says about every platform.
/// </summary>
public class NativeLicenceTests
{
    private const string Package = "NetVips.Native";
    private const string NoticesPath = "THIRD-PARTY-NOTICES.md";

    private readonly ITestOutputHelper _output;

    public NativeLicenceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Listed_parts_are_those_of_the_restored_package()
    {
        Manifest manifest = await ReadManifestAsync();
        string[] listed = manifest.Parts.Select(part => $"{part.Name} {part.Version} {part.Licence}").ToArray();
        List<string> folders = PlatformFolders(manifest.Version);

        foreach (string folder in folders)
        {
            string[] shipped = await PartsThatNeedSourcesAsync(folder);
            _output.WriteLine($"[licences] {Directory.GetParent(folder)!.Name}: {string.Join(", ", shipped)}");
            listed.Should().BeEquivalentTo(shipped, "that is what {0} holds", folder);
        }

        folders.Should().HaveCountGreaterThanOrEqualTo(2, "the package brings a file for each platform");
    }

    [Fact]
    public async Task Listed_version_is_the_one_the_project_uses()
    {
        string? used = XDocument.Load(RepoRoot.Combine("src", "FlowForge.Core", "FlowForge.Core.csproj")).Descendants("PackageReference")
            .Single(reference => string.Equals((string?)reference.Attribute("Include"), Package, StringComparison.Ordinal))
            .Attribute("Version")?.Value;

        Manifest manifest = await ReadManifestAsync();
        manifest.Package.Should().Be(Package);
        manifest.Version.Should().Be(used);
    }

    [Fact]
    public async Task Every_source_has_an_address_a_hash_and_a_name_of_its_own()
    {
        Manifest manifest = await ReadManifestAsync();
        foreach (Part part in manifest.Parts)
        {
            part.Url.Should().Contain(part.Version, "the address of {0} must follow its version", part.Name);
        }

        var sources = manifest.Parts.Select(part => (part.File, part.Url, part.Sha256))
            .Concat(manifest.BuildFiles.Select(file => (file.File, file.Url, file.Sha256)))
            .ToList();
        manifest.BuildFiles.Should().NotBeEmpty("the sources include the scripts that build the file");
        sources.Should().OnlyContain(source => source.Url.StartsWith("https://", StringComparison.Ordinal));
        sources.Should().OnlyContain(source => source.Sha256.Length == 64 && source.Sha256.All(char.IsAsciiHexDigitLower));
        sources.Select(source => source.File).Should().OnlyHaveUniqueItems("a release puts them into one folder");
        sources.Select(source => source.Sha256).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Notices_name_every_part_and_the_licence_texts_are_there()
    {
        Manifest manifest = await ReadManifestAsync();
        string notices = await File.ReadAllTextAsync(RepoRoot.Combine(NoticesPath));
        manifest.Parts.Where(part => !notices.Contains($"| {part.Name} |", StringComparison.Ordinal)).Select(part => part.Name)
            .Should().BeEmpty("{0} has a row for each", NoticesPath);

        (string File, string Title)[] texts =
        [
            ("LGPL-3.0.txt", "GNU LESSER GENERAL PUBLIC LICENSE"),
            ("GPL-3.0.txt", "GNU GENERAL PUBLIC LICENSE"),
            ("MPL-1.1.txt", "MOZILLA PUBLIC LICENSE"),
            ("NetVips-MIT.txt", "MIT License"),
        ];
        foreach ((string file, string title) in texts)
        {
            string first = (await File.ReadAllLinesAsync(RepoRoot.Combine("licenses", file)))[0];
            first.Trim().Should().Be(title);
            notices.Should().Contain($"licenses/{file}");
        }
    }

    // The LGPL lets users put a changed library in place of ours. Inside one single file they could not.
    [Fact]
    public void Picture_library_stays_a_file_of_its_own()
    {
        string[] files =
        [
            .. Directory.GetFiles(RepoRoot.Combine("src"), "*.csproj", SearchOption.AllDirectories),
            .. Directory.GetFiles(RepoRoot.Combine(".github", "workflows"), "*.yml"),
            RepoRoot.Combine("Directory.Build.props"),
        ];

        files.Where(file => File.ReadAllText(file).Contains("IncludeNativeLibrariesForSelfExtract", StringComparison.OrdinalIgnoreCase))
            .Should().BeEmpty();
    }

    private static async Task<Manifest> ReadManifestAsync()
    {
        await using FileStream file = File.OpenRead(RepoRoot.Combine("licenses", "native-components.json"));
        return (await JsonSerializer.DeserializeAsync<Manifest>(file, JsonSerializerOptions.Web))!;
    }

    // Where the last restore put the package's folder for each platform.
    private static List<string> PlatformFolders(string version)
    {
        using var assets = JsonDocument.Parse(File.ReadAllText(RepoRoot.Combine("src", "FlowForge.Core", "obj", "project.assets.json")));
        var roots = assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(folder => folder.Name).ToList();
        return assets.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(library => library.Name.StartsWith(Package + ".", StringComparison.Ordinal) && library.Name.EndsWith("/" + version, StringComparison.Ordinal))
            .Select(library => library.Value.GetProperty("path").GetString()!)
            .Select(path => roots.Select(root => Path.Combine([root, .. path.Split('/')])).First(Directory.Exists))
            .ToList();
    }

    // The rows of the package's own notice whose licence asks for sources, each with its version from the file beside it.
    private static async Task<string[]> PartsThatNeedSourcesAsync(string folder)
    {
        Dictionary<string, string> versions = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(Path.Combine(folder, "versions.json")))!;
        return (await File.ReadAllLinesAsync(Path.Combine(folder, NoticesPath)))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length == 4 && (cells[2].Contains("GPL", StringComparison.Ordinal) || cells[2].Contains("Mozilla", StringComparison.Ordinal)))
            .Select(cells => $"{cells[1]} {VersionOf(cells[1])} {cells[2]}")
            .ToArray();

        // That file drops the "lib" of some names.
        string VersionOf(string name) =>
            versions.GetValueOrDefault(name) ?? versions.GetValueOrDefault(name.Replace("lib", string.Empty, StringComparison.Ordinal)) ?? "of unknown version";
    }

    private sealed record Manifest(string Package, string Version, IReadOnlyList<Part> Parts, IReadOnlyList<BuildFile> BuildFiles);

    private sealed record Part(string Name, string Version, string Licence, string File, string Url, string Sha256);

    private sealed record BuildFile(string File, string Use, string Url, string Sha256);
}
