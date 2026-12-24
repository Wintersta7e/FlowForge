using System.Text.Json;
using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

public class RenameRegexNodeTests
{
    private readonly ITestOutputHelper _output;

    public RenameRegexNodeTests(ITestOutputHelper output) => _output = output;

    private static Dictionary<string, JsonElement> MakeConfig(object obj)
    {
        string json = JsonSerializer.Serialize(obj);
        var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    private static FileJob MakeJob(string filePath)
    {
        return new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };
    }

    [Fact]
    public async Task Filename_regex_replacement_replaces_digits_with_X()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"\d+", replacement = "X" }));

        FileJob job = MakeJob(Path.Combine(Path.GetTempPath(), "photo123.jpg"));
        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        FileJob output = result.Single();
        output.FileName.Should().Be("photoX.jpg");
    }

    [Fact]
    public async Task Capture_groups_with_backreferences_in_replacement()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"(\w+)-(\w+)", replacement = "$2_$1" }));

        FileJob job = MakeJob(Path.Combine(Path.GetTempPath(), "hello-world.txt"));
        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        FileJob output = result.Single();
        output.FileName.Should().Be("world_hello.txt");
    }

    [Fact]
    public async Task Scope_filename_only_matches_filename_part()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = "tmp", replacement = "REPLACED", scope = "filename" }));

        FileJob job = MakeJob(Path.Combine(Path.GetTempPath(), "tmp_file.txt"));
        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        FileJob output = result.Single();
        output.FileName.Should().Be("REPLACED_file.txt");
        output.DirectoryName.Should().Be(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar));
    }

    [Fact]
    public async Task Scope_fullpath_matches_entire_path_within_directory()
    {
        // Use non-hex characters (klm) so the pattern can't accidentally match
        // inside the hex GUID portion of the temp directory path.
        using var tempDir = new TempDirectory();
        tempDir.CreateFiles("klm_test.txt");

        string filePath = Path.Combine(tempDir.Path, "klm_test.txt");
        FileJob job = MakeJob(filePath);

        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = "klm", replacement = "xyz", scope = "fullpath" }));

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        FileJob output = result.Single();
        output.FileName.Should().Be("xyz_test.txt");
        output.DirectoryName.Should().Be(tempDir.Path);
    }

    /// <summary>A drive the whole path starts with is no part of a name; in the middle of it a colon is one.</summary>
    [Theory]
    [InlineData("^", "D:/x", "fullpath", true)]
    [InlineData("^", @"D:\x", "fullpath", true)]
    [InlineData("^.:", "D:$1", "fullpath", true)]
    [InlineData("^.:", "D:", "fullpath", true)]
    [InlineData("^.:", "D:", "filename", false)]
    [InlineData("^", "D:x", "fullpath", false)]
    [InlineData("^", "D:/x:y", "fullpath", false)]
    [InlineData("^", "x/D:/y", "fullpath", false)]
    [InlineData("(a)(?<n>b)", "$2_${n}_$&_$$", "filename", true)]
    [InlineData("a", "a?", "filename", false)]
    public void Drive_and_references_are_allowed_and_other_characters_are_not(string pattern, string replacement, string scope, bool allowed)
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        Action act = () => node.Configure(MakeConfig(new { pattern, replacement, scope }));

        if (allowed)
        {
            act.Should().NotThrow();
        }
        else
        {
            act.Should().Throw<NodeConfigurationException>().WithMessage("Rename (Regex): A name cannot contain \"*\". Windows does not allow *");
        }
    }

    [Theory]
    [InlineData("klm")]
    [InlineData("^|klm")]
    public async Task Drive_that_lands_inside_the_path_fails_the_file(string pattern)
    {
        using var tempDir = new TempDirectory();
        FileJob job = MakeJob(Path.Combine(tempDir.Path, "klm.txt"));
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern, replacement = "D:/x", scope = "fullpath" }));

        Func<Task> act = () => node.TransformAsync(job, TestRunContext.Dry());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("A name cannot contain \":\".*");
    }

    [Theory]
    [InlineData("archive/")]
    [InlineData(@"archive\")]
    [InlineData("archive/old//")]
    [InlineData("")]
    public async Task Whole_path_that_ends_in_a_folder_has_no_file_name(string replacement)
    {
        using var tempDir = new TempDirectory();
        FileJob job = MakeJob(Path.Combine(tempDir.Path, "photo.jpg"));
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"photo\.jpg$", replacement, scope = "fullpath" }));

        Func<Task> act = () => node.TransformAsync(job, TestRunContext.Dry());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("The new name is empty.");
    }

    [Fact]
    public async Task Whole_path_that_ends_in_a_folder_only_may_fail_while_the_name_is_a_guess()
    {
        using var tempDir = new TempDirectory();
        FileJob job = MakeJob(Path.Combine(tempDir.Path, "photo.jpg"));
        job.NameIsGuess = true;
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"photo\.jpg$", replacement = "archive/", scope = "fullpath" }));

        await node.TransformAsync(job, TestRunContext.Dry());

        job.CurrentPath.Should().Be(Path.Combine(tempDir.Path, "archive", "unknown"));
        job.MayFailAtRun.Should().BeTrue();
    }

    [Fact]
    public async Task Fullpath_path_traversal_sets_failed_status()
    {
        using var tempDir = new TempDirectory();
        tempDir.CreateFiles("safe.txt");

        string filePath = Path.Combine(tempDir.Path, "safe.txt");
        FileJob job = MakeJob(filePath);

        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = "safe\\.txt", replacement = "../escaped.txt", scope = "fullpath" }));

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());
        result.Should().ContainSingle();
        job.Status.Should().Be(FileJobStatus.Failed);
        job.ErrorMessage.Should().Contain("path traversal blocked");
    }

    [Fact]
    public void Missing_pattern_throws_NodeConfigurationException()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        Dictionary<string, JsonElement> config = MakeConfig(new { replacement = "X" });

        Action act = () => node.Configure(config);
        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*no regex pattern is set*");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void Empty_or_whitespace_pattern_throws_friendly_configuration_error(string emptyPattern)
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        Dictionary<string, JsonElement> config = MakeConfig(new { pattern = emptyPattern, replacement = "X" });

        Action act = () => node.Configure(config);

        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*regex pattern*");
    }

    [Fact]
    public void Invalid_regex_throws_NodeConfigurationException()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);

        Action act = () => node.Configure(MakeConfig(new { pattern = "[invalid", replacement = "X" }));
        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*Invalid regex*");
    }

    [Fact]
    public void Missing_replacement_throws_NodeConfigurationException()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        Dictionary<string, JsonElement> config = MakeConfig(new { pattern = @"\d+" });

        Action act = () => node.Configure(config);
        act.Should().Throw<NodeConfigurationException>()
            .WithMessage("*no replacement is set*");
    }

    [Fact]
    public async Task No_matches_leaves_filename_unchanged()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"\d+", replacement = "X" }));

        FileJob job = MakeJob(Path.Combine(Path.GetTempPath(), "nodigits.txt"));
        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        FileJob output = result.Single();
        output.FileName.Should().Be("nodigits.txt");
    }

    [Fact]
    public async Task DryRun_updates_CurrentPath_without_calling_File_Move()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"\d+", replacement = "X" }));

        string inputPath = Path.Combine("/nonexistent/path", "file99.txt");
        FileJob job = MakeJob(inputPath);
        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        FileJob output = result.Single();
        output.FileName.Should().Be("fileX.txt");
        output.CurrentPath.Should().Be(Path.Combine(Path.GetDirectoryName(inputPath)!, "fileX.txt"));
        output.NodeLog.Should().ContainSingle()
            .Which.Should().Contain("RenameRegex:");
    }

    [Fact]
    public async Task CancellationToken_cancelled_throws_OperationCanceledException()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"\d+", replacement = "X" }));

        FileJob job = MakeJob(Path.Combine(Path.GetTempPath(), "file1.txt"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => node.TransformAsync(job, TestRunContext.Dry(), ct: cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TransformAsync_pathological_regex_times_out_and_fails()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = @"(a+)+$", replacement = "x", scope = "filename" }));

        // Pathological input: many 'a's followed by '!' to trigger catastrophic backtracking
        string maliciousName = new string('a', 30) + "!.txt";
        FileJob job = MakeJob(Path.Combine(Path.GetTempPath(), maliciousName));

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        result.Should().ContainSingle();
        job.Status.Should().Be(FileJobStatus.Failed);
        job.ErrorMessage.Should().Contain("regex match timed out");
    }

    [Fact]
    public async Task Fullpath_scope_happy_path_with_real_file()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "old_name.txt");
        File.WriteAllText(filePath, "test");

        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);
        node.Configure(MakeConfig(new { pattern = "old_name", replacement = "new_name", scope = "fullpath" }));

        FileJob job = MakeJob(filePath);
        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().ContainSingle();
        string expectedPath = Path.Combine(dir.Path, "new_name.txt");
        result.First().CurrentPath.Should().Be(expectedPath);
        File.Exists(expectedPath).Should().BeFalse("a rename changes only the job's name");
        File.ReadAllText(filePath).Should().Be("test");
    }

    [Fact]
    public void Filename_scope_rejects_path_separator_in_replacement()
    {
        var node = new RenameRegexNode(NullLogger<RenameRegexNode>.Instance);

        Action act = () => node.Configure(MakeConfig(new { pattern = "file", replacement = "sub/file", scope = "filename" }));

        act.Should().Throw<NodeConfigurationException>().WithMessage("*Set Scope to fullpath to make folders.");
    }

    [Fact]
    public async Task Case_only_rename_never_delivers_a_sibling()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        string output = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(input);
        bool caseSensitive = CaseSensitivityProbe.IsCaseSensitive(input);
        string upper = Path.Combine(input, "Photo.txt");
        string lower = Path.Combine(input, "photo.txt");
        await File.WriteAllTextAsync(upper, "UPPER");
        if (caseSensitive)
        {
            await File.WriteAllTextAsync(lower, "LOWER");
        }

        NodeDefinition source = Node("FolderInput", new { path = input, filter = "Photo.txt" });
        NodeDefinition rename = Node("RenameRegex", new { pattern = "^P", replacement = "p" });
        NodeDefinition sink = Node("FolderOutput", new { path = output });
        var graph = new PipelineGraph
        {
            Nodes = { source, rename, sink },
            Connections = { Wire(source, rename), Wire(rename, sink) },
        };

        ExecutionResult result = await CreateRunner(dir.StagingRoot).RunAsync(graph);

        // Where both names exist the source takes both files, and the rename gives them one name.
        var delivered = new Dictionary<string, (string Name, string Content)>(StringComparer.Ordinal);
        foreach (FileJob job in result.Jobs.Where(job => job.Status == FileJobStatus.Succeeded))
        {
            delivered[Path.GetFileName(job.OriginalPath)] = (Path.GetFileName(job.CurrentPath), await File.ReadAllTextAsync(job.CurrentPath));
        }

        string because = $"caseSensitive={caseSensitive}; " + string.Join("; ", delivered.Select(file => $"{file.Key} -> {file.Value.Name} = {file.Value.Content}"));
        _output.WriteLine(because);
        result.Jobs.Should().HaveCount(caseSensitive ? 2 : 1, because);
        Directory.GetFiles(output, "*", SearchOption.AllDirectories).Should().HaveCount(result.Jobs.Count, because);
        delivered["Photo.txt"].Should().Be(("photo.txt", "UPPER"), because);
        if (caseSensitive)
        {
            delivered["photo.txt"].Should().Be(("photo_1.txt", "LOWER"), because);
        }

        (await File.ReadAllTextAsync(upper)).Should().Be("UPPER", because);
        if (caseSensitive)
        {
            (await File.ReadAllTextAsync(lower)).Should().Be("LOWER", because);
        }
    }

    private static PipelineRunner CreateRunner(string stagingRoot) =>
        new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: stagingRoot);

    private static NodeDefinition Node(string typeKey, object config) => new()
    {
        TypeKey = typeKey,
        Config = JsonSerializer.SerializeToElement(config).EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal),
    };

    private static Connection Wire(NodeDefinition from, NodeDefinition to) => new() { FromNode = from.Id, ToNode = to.Id };
}
