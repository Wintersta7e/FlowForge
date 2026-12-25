using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Repository;

/// <summary>
/// The picture library's file holds many parts. Each may be passed on only with its licence text, some only with a way
/// to their sources. <c>licenses/native-components.json</c> lists them, and <c>scripts/collect-native-licences.sh</c>
/// fetches texts and sources by it, so it must say what the restored package itself says about every platform.
/// </summary>
public partial class NativeLicenceTests
{
    private const string Package = "NetVips.Native";
    private const string NoticesPath = "THIRD-PARTY-NOTICES.md";

    private readonly ITestOutputHelper _output;

    public NativeLicenceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Listed_parts_are_those_of_the_restored_package()
    {
        Manifest manifest = await ReadManifestAsync();
        string[] listed = manifest.Parts.Select(part => Row(part.Name, part.Version, part.Licence)).ToArray();
        List<string> folders = PlatformFolders(manifest.Version);

        foreach (string folder in folders)
        {
            string[] shipped = await PartsOfAsync(folder);
            _output.WriteLine($"[licences] {Directory.GetParent(folder)!.Name}: {string.Join(", ", shipped)}");
            listed.Should().BeEquivalentTo(shipped, "that is what {0} holds", folder);
        }

        folders.Should().HaveCountGreaterThanOrEqualTo(2, "the package brings a file for each platform");
    }

    // The LGPL asks for all that is needed to build the one file again, so it reaches parts under other licences too.
    [Fact]
    public async Task Collected_sources_are_those_of_every_part_with_an_archive() =>
        (await File.ReadAllLinesAsync(RepoRoot.Combine("scripts", "collect-native-licences.sh"))).Should()
            .ContainSingle(line => line.EndsWith(" >\"$work/sources\"", StringComparison.Ordinal))
            .Which.Should().Be("query '(.parts + .buildFiles)[] | select(.file) | .file' >\"$work/sources\"");

    // Needs the tools a release is built with, and only Linux builds one.
    // A server that is busy may ask for a pause of any length, and curl obeys without a word. A release build has hung in a download for half an hour.
    [Fact]
    public async Task A_download_waits_a_limited_time_and_names_the_address_that_failed()
    {
        string script = await File.ReadAllTextAsync(RepoRoot.Combine("scripts", "collect-native-licences.sh"));
        script.Should().Contain("--retry-max-time 300").And.Contain("--max-time 600").And.Contain("%{onerror}%{stderr}").And.Contain("%{url}");
    }

    [Fact]
    public async Task Release_check_asks_for_the_archive_of_every_part_and_for_nothing_else()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Manifest manifest = await ReadManifestAsync();
        string[] archives = [.. manifest.Parts.Where(part => part.File is not null).Select(part => part.File!), .. manifest.BuildFiles.Select(file => file.File)];
        const string unlisted = "unlisted-1.0.tar.gz";
        string name = ProductName() + "-picture-library-sources";
        using var temp = new TempDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, name)).FullName;
        File.Copy(RepoRoot.Combine("licenses", "native-components.json"), Path.Combine(folder, "native-components.json"));

        // Every second archive is not there, and the others hold something else.
        foreach (string file in archives.Where((_, index) => index % 2 == 0).Append(unlisted))
        {
            await File.WriteAllTextAsync(Path.Combine(folder, file), "not the archive");
        }

        await ZipFile.CreateFromDirectoryAsync(folder, Path.Combine(temp.OutputPath, name + ".zip"), CompressionLevel.Fastest, includeBaseDirectory: true);
        (int exitCode, string[] errors) = await CheckReleaseAsync(temp.OutputPath);

        _output.WriteLine(string.Join('\n', errors));
        exitCode.Should().Be(1);
        errors.Where(line => line.StartsWith("FAIL sources: ", StringComparison.Ordinal)).Should().BeEquivalentTo(
        [
            .. archives.Select(file => $"FAIL sources: {file} is not there or not the file its SHA-256 names"),
            $"FAIL sources: {unlisted} is there, but the list of parts does not name it",
            "FAIL sources: no Rust package was found",
        ]);
    }

    // Whoever unpacks a download gets all of it, so nothing may lie beside the one folder that is checked.
    [Fact]
    public async Task Release_check_names_whatever_lies_beside_the_folder_of_a_download()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var temp = new TempDirectory();
        (string Label, string Folder)[] downloads = await WriteDownloadsWithStraysAsync(temp);
        (int exitCode, string[] errors) = await CheckReleaseAsync(temp.OutputPath);

        _output.WriteLine(string.Join('\n', errors));
        exitCode.Should().Be(1);
        errors.Where(line => line.Contains(" lies beside ", StringComparison.Ordinal)).Should().BeEquivalentTo(
            downloads.SelectMany(download => new[] { "stray.txt", "stray folder" }
                .Select(stray => $"FAIL {download.Label}: {stray} lies beside the folder {download.Folder}")));
    }

    // A listing that fails shows nothing, which must not pass for a download with nothing in it to complain about.
    [Fact]
    public async Task Release_check_fails_when_a_download_cannot_be_listed()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var temp = new TempDirectory();
        await WriteDownloadsWithStraysAsync(temp);
        string tools = Directory.CreateDirectory(Path.Combine(temp.Path, "tools")).FullName;
        string find = Path.Combine(tools, "find");
        await File.WriteAllTextAsync(find, "#!/bin/sh\nexit 1\n");
        File.SetUnixFileMode(find, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        (int exitCode, string[] errors) = await CheckReleaseAsync(temp.OutputPath, tools);

        _output.WriteLine(string.Join('\n', errors));
        exitCode.Should().Be(1);
        errors.Where(line => line.EndsWith(" could not be listed", StringComparison.Ordinal)).Should().BeEquivalentTo(
        [
            "FAIL win-x64: the unpacked download could not be listed",
            "FAIL linux-x64: the unpacked download could not be listed",
            "FAIL sources: the unpacked download could not be listed",
            "FAIL sources: the folder could not be listed",
        ]);
    }

    // Three archives, each with its folder and two things beside it.
    private static async Task<(string Label, string Folder)[]> WriteDownloadsWithStraysAsync(TempDirectory temp)
    {
        string product = ProductName();
        (string Label, string Folder, string Ending)[] downloads =
        [
            ("win-x64", product + "-win-x64", ".zip"),
            ("linux-x64", product + "-linux-x64", ".tar.gz"),
            ("sources", product + "-picture-library-sources", ".zip"),
        ];
        foreach ((string label, string folder, string ending) in downloads)
        {
            string content = Path.Combine(temp.Path, label);
            Directory.CreateDirectory(Path.Combine(content, folder));
            Directory.CreateDirectory(Path.Combine(content, "stray folder"));
            await File.WriteAllTextAsync(Path.Combine(content, "stray.txt"), "left behind");

            string archive = Path.Combine(temp.OutputPath, folder + ending);
            if (string.Equals(ending, ".zip", StringComparison.Ordinal))
            {
                await ZipFile.CreateFromDirectoryAsync(content, archive, CompressionLevel.Fastest, includeBaseDirectory: false);
            }
            else
            {
                await using FileStream file = File.Create(archive);
                await using var gzip = new GZipStream(file, CompressionLevel.Fastest);
                await TarFile.CreateFromDirectoryAsync(content, gzip, includeBaseDirectory: false);
            }
        }

        return [.. downloads.Select(download => (download.Label, download.Folder))];
    }

    [Fact]
    public async Task Every_part_names_the_files_that_hold_its_licence()
    {
        Manifest manifest = await ReadManifestAsync();
        Part[] all = [.. manifest.Parts, .. manifest.Runtimes];
        all.Where(part => part.LicenceFiles is not { Count: > 0 }).Select(part => part.Name).Should().BeEmpty("each part has a licence text");
        all.SelectMany(part => part.LicenceFiles)
            .Where(file => file.Split('/').Any(name => name is "" or "." or "..") || file.Contains('\\', StringComparison.Ordinal))
            .Should().BeEmpty("the script writes below a folder of the part");
        all.Select(part => part.Name).Should().OnlyHaveUniqueItems("each part has a folder of its own");
    }

    // The package's notice does not name these, and only the shipped files tell which versions are inside.
    [Fact]
    public async Task Runtimes_are_those_the_shipped_files_were_built_with()
    {
        Manifest manifest = await ReadManifestAsync();
        manifest.Runtimes.Should().NotBeEmpty();
        List<string> shipped = [];
        foreach (string folder in PlatformFolders(manifest.Version))
        {
            foreach (string file in Directory.GetFiles(Path.Combine(folder, "runtimes"), "libvips*", SearchOption.AllDirectories))
            {
                shipped.Add(Encoding.Latin1.GetString(await File.ReadAllBytesAsync(file)));
            }
        }

        manifest.Runtimes.Where(runtime => string.IsNullOrEmpty(runtime.Trace) || !shipped.Exists(file => file.Contains(runtime.Trace, StringComparison.Ordinal)))
            .Select(runtime => runtime.Name).Should().BeEmpty("a file of the package holds the trace of each");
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
        foreach (Part part in manifest.Parts.Where(part => part.Within is null))
        {
            // Some projects write 2.14.3 as 2-14-3 or 2_14_3 in their addresses.
            part.Url!.Replace('-', '.').Replace('_', '.').Should().Contain(part.Version, "the address of {0} must follow its version", part.Name);
        }

        Part[] within = [.. manifest.Parts.Where(part => part.Within is not null)];
        within.Should().OnlyContain(part => part.File == null && part.Url == null && part.Sha256 == null, "its text comes from the archive of another part");
        within.Select(part => part.Within).Should().BeSubsetOf(manifest.Parts.Where(part => part.File is not null).Select(part => part.Name));

        var sources = manifest.Parts.Except(within).Concat(manifest.Runtimes)
            .Select(part => (File: part.File!, Url: part.Url!, Sha256: part.Sha256!))
            .Concat(manifest.BuildFiles.Select(file => (file.File, file.Url, file.Sha256)))
            .ToList();
        manifest.BuildFiles.Should().NotBeEmpty("the sources include the scripts that build the file");
        sources.Should().OnlyContain(source => source.Url.StartsWith("https://", StringComparison.Ordinal));
        // Such an address packs the files anew when asked, and then the same content can have another hash.
        sources.Should().NotContain(source => source.Url.Contains("/-/archive/", StringComparison.Ordinal), "a release needs files that stay as they are");
        sources.Should().OnlyContain(source => source.Sha256.Length == 64 && source.Sha256.All(char.IsAsciiHexDigitLower));
        sources.Select(source => source.File).Should().OnlyHaveUniqueItems("a release puts them into one folder");
        sources.Select(source => source.Sha256).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Notices_name_every_part_with_licence_and_holder()
    {
        Manifest manifest = await ReadManifestAsync();
        var rows = (await File.ReadAllLinesAsync(RepoRoot.Combine(NoticesPath)))
            .SkipWhile(line => !string.Equals(line, "## Picture library", StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length == 5 && !cells[1].StartsWith("---", StringComparison.Ordinal))
            .Skip(1)
            .ToList();

        rows.Select(cells => cells[1]).Should().BeEquivalentTo(manifest.Parts.Concat(manifest.Runtimes).Select(part => part.Name));
        rows.Should().OnlyContain(cells => cells[2].Length > 0 && cells[3].Length > 0, "each row names a licence and a holder");
        rows.Where(cells => cells[2].Contains("GPL", StringComparison.Ordinal) || cells[2].Contains("MPL", StringComparison.Ordinal)).Select(cells => cells[1])
            .Should().BeEquivalentTo(
                manifest.Parts.Where(part => part.Licence.Contains("GPL", StringComparison.Ordinal) || part.Licence.Contains("Mozilla", StringComparison.Ordinal))
                    .Select(part => part.Name),
                "these licences ask for sources");
    }

    [Fact]
    public async Task General_licence_texts_are_there()
    {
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

    private static async Task<(int ExitCode, string[] Errors)> CheckReleaseAsync(string downloads, string? toolsFirst = null)
    {
        var startInfo = new ProcessStartInfo("bash", [RepoRoot.Combine("scripts", "release.sh"), "check", downloads]) { UseShellExecute = false, RedirectStandardError = true };
        if (toolsFirst is not null)
        {
            startInfo.Environment["PATH"] = toolsFirst + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        }

        using Process process = Process.Start(startInfo)!;
        string errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string[] lines = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Where(line => line.EndsWith(" is not installed", StringComparison.Ordinal)).Should().BeEmpty("the check needs this tool");
        return (process.ExitCode, lines);
    }

    private static string ProductName() => XDocument.Load(RepoRoot.Combine("Directory.Build.props")).Descendants("Product").Single().Value;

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

    // The rows of the package's own notice, links reduced to their words, each with its version from the file beside it.
    private static async Task<string[]> PartsOfAsync(string folder)
    {
        Dictionary<string, string> versions = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(Path.Combine(folder, "versions.json")))!;
        return (await File.ReadAllLinesAsync(Path.Combine(folder, NoticesPath)))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length == 4)
            .Skip(2)
            .Select(cells => Row(cells[1], VersionOf(cells[1]), MarkdownLink().Replace(cells[2], "${words}")))
            .ToArray();

        // That file drops the "lib" of some names, shortens one, and leaves out a part that lives in the archive of another.
        string? VersionOf(string name) =>
            versions.GetValueOrDefault(name)
            ?? versions.GetValueOrDefault(name.Replace("lib", string.Empty, StringComparison.Ordinal))
            ?? (string.Equals(name, "libultrahdr", StringComparison.Ordinal) ? versions["uhdr"] : null);
    }

    private static string Row(string name, string? version, string licence) => $"{name}, {version ?? "no version of its own"}, {licence}";

    [GeneratedRegex(@"\[(?<words>[^\]]*)\]\([^)]*\)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MarkdownLink();

    private sealed record Manifest(string Package, string Version, IReadOnlyList<Part> Parts, IReadOnlyList<Part> Runtimes, IReadOnlyList<BuildFile> BuildFiles);

    // Within names the part whose archive holds this one. Trace is a text the shipped file has only with this runtime.
    private sealed record Part(
        string Name,
        string? Version,
        string Licence,
        IReadOnlyList<string> LicenceFiles,
        string? Within,
        string? File,
        string? Url,
        string? Sha256,
        string? Trace);

    private sealed record BuildFile(string File, string Use, string Url, string Sha256);
}
