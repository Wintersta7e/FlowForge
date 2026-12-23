using System.Text.Json;
using FluentAssertions;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Nodes.Base;
using FlowForge.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Nodes;

public class FilterNodeTests
{
    private static string FakePath(string filename) => Path.Combine(Path.GetTempPath(), filename);

    private static Dictionary<string, JsonElement> MakeConfig(object conditions)
    {
        string json = JsonSerializer.Serialize(new { conditions });
        var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    [Fact]
    public async Task File_matching_extension_passes()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "extension", @operator = "equals", value = ".jpg" }
        }));

        var job = new FileJob
        {
            OriginalPath = FakePath("photo.jpg"),
            CurrentPath = FakePath("photo.jpg"),
            ContentPath = FakePath("photo.jpg")
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());
        result.Should().HaveCount(1);
        result.First().NodeLog.Should().Contain(l => l.Contains("passed"));
    }

    [Fact]
    public async Task File_not_matching_extension_is_dropped()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "extension", @operator = "equals", value = ".jpg" }
        }));

        var job = new FileJob
        {
            OriginalPath = FakePath("document.pdf"),
            CurrentPath = FakePath("document.pdf"),
            ContentPath = FakePath("document.pdf")
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());
        result.Should().BeEmpty();
        job.Status.Should().Be(FileJobStatus.Skipped);
    }

    [Fact]
    public async Task Contains_operator_matches_substring()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "filename", @operator = "contains", value = "photo" }
        }));

        var job = new FileJob
        {
            OriginalPath = FakePath("my_photo_001.jpg"),
            CurrentPath = FakePath("my_photo_001.jpg"),
            ContentPath = FakePath("my_photo_001.jpg")
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());
        result.Should().HaveCount(1);
    }

    [Fact]
    public async Task Matches_operator_uses_regex()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "filename", @operator = "matches", value = @"^\d{3}\.jpg$" }
        }));

        var jobMatch = new FileJob
        {
            OriginalPath = FakePath("001.jpg"),
            CurrentPath = FakePath("001.jpg"),
            ContentPath = FakePath("001.jpg")
        };
        var jobNoMatch = new FileJob
        {
            OriginalPath = FakePath("abc.jpg"),
            CurrentPath = FakePath("abc.jpg"),
            ContentPath = FakePath("abc.jpg")
        };

        IEnumerable<FileJob> resultMatch = await node.TransformAsync(jobMatch, TestRunContext.Dry());
        IEnumerable<FileJob> resultNoMatch = await node.TransformAsync(jobNoMatch, TestRunContext.Dry());

        resultMatch.Should().HaveCount(1);
        resultNoMatch.Should().BeEmpty();
    }

    [Fact]
    public async Task Size_filter_with_real_file()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "small.txt");
        File.WriteAllText(filePath, "hello");

        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "size", @operator = "lessThan", value = "1000" }
        }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());
        result.Should().HaveCount(1);
    }

    [Fact]
    public async Task Multiple_conditions_all_must_match()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "extension", @operator = "equals", value = ".jpg" },
            new { field = "filename", @operator = "startsWith", value = "photo" }
        }));

        var jobBoth = new FileJob
        {
            OriginalPath = FakePath("photo_001.jpg"),
            CurrentPath = FakePath("photo_001.jpg"),
            ContentPath = FakePath("photo_001.jpg")
        };
        var jobExtOnly = new FileJob
        {
            OriginalPath = FakePath("document.jpg"),
            CurrentPath = FakePath("document.jpg"),
            ContentPath = FakePath("document.jpg")
        };

        IEnumerable<FileJob> resultBoth = await node.TransformAsync(jobBoth, TestRunContext.Dry());
        IEnumerable<FileJob> resultExtOnly = await node.TransformAsync(jobExtOnly, TestRunContext.Dry());

        resultBoth.Should().HaveCount(1);
        resultExtOnly.Should().BeEmpty();
    }

    [Fact]
    public async Task Regex_timeout_sets_failed_and_returns_empty()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        // Catastrophic backtracking pattern: named group still captured with ExplicitCapture
        node.Configure(MakeConfig(new[]
        {
            new { field = "filename", @operator = "matches", value = @"^(?<g>a+)+$" }
        }));

        var job = new FileJob
        {
            OriginalPath = Path.Combine(Path.GetTempPath(), new string('a', 50) + "!.txt"),
            CurrentPath = Path.Combine(Path.GetTempPath(), new string('a', 50) + "!.txt"),
            ContentPath = Path.Combine(Path.GetTempPath(), new string('a', 50) + "!.txt")
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());
        result.Should().BeEmpty();
        job.Status.Should().Be(FileJobStatus.Failed);
        job.ErrorMessage.Should().Contain("regex match timed out");
    }

    [Fact]
    public void Missing_conditions_throws()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        var config = new Dictionary<string, JsonElement>();

        Action act = () => node.Configure(config);
        act.Should().Throw<NodeConfigurationException>();
    }

    [Fact]
    public async Task CancellationToken_cancelled_throws_OperationCanceledException()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "extension", @operator = "equals", value = ".jpg" }
        }));

        var job = new FileJob
        {
            OriginalPath = FakePath("test.jpg"),
            CurrentPath = FakePath("test.jpg"),
            ContentPath = FakePath("test.jpg")
        };

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => node.TransformAsync(job, TestRunContext.Dry(), ct: cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task NotEquals_operator_drops_matching_file()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "extension", @operator = "notequals", value = ".tmp" }
        }));

        var jobTmp = new FileJob { OriginalPath = FakePath("a.tmp"), CurrentPath = FakePath("a.tmp"), ContentPath = FakePath("a.tmp") };
        var jobJpg = new FileJob { OriginalPath = FakePath("b.jpg"), CurrentPath = FakePath("b.jpg"), ContentPath = FakePath("b.jpg") };

        IEnumerable<FileJob> resultTmp = await node.TransformAsync(jobTmp, TestRunContext.Dry());
        IEnumerable<FileJob> resultJpg = await node.TransformAsync(jobJpg, TestRunContext.Dry());

        resultTmp.Should().BeEmpty();
        resultJpg.Should().HaveCount(1);
    }

    [Fact]
    public async Task StartsWith_operator_filters_by_prefix()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "filename", @operator = "startswith", value = "IMG_" }
        }));

        var jobMatch = new FileJob { OriginalPath = FakePath("IMG_001.jpg"), CurrentPath = FakePath("IMG_001.jpg"), ContentPath = FakePath("IMG_001.jpg") };
        var jobMiss = new FileJob { OriginalPath = FakePath("DSC_001.jpg"), CurrentPath = FakePath("DSC_001.jpg"), ContentPath = FakePath("DSC_001.jpg") };

        (await node.TransformAsync(jobMatch, TestRunContext.Dry())).Should().HaveCount(1);
        (await node.TransformAsync(jobMiss, TestRunContext.Dry())).Should().BeEmpty();
    }

    [Fact]
    public async Task EndsWith_operator_filters_by_suffix()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "filename", @operator = "endswith", value = "_final.jpg" }
        }));

        var jobMatch = new FileJob { OriginalPath = FakePath("photo_final.jpg"), CurrentPath = FakePath("photo_final.jpg"), ContentPath = FakePath("photo_final.jpg") };
        var jobMiss = new FileJob { OriginalPath = FakePath("photo_draft.jpg"), CurrentPath = FakePath("photo_draft.jpg"), ContentPath = FakePath("photo_draft.jpg") };

        (await node.TransformAsync(jobMatch, TestRunContext.Dry())).Should().HaveCount(1);
        (await node.TransformAsync(jobMiss, TestRunContext.Dry())).Should().BeEmpty();
    }

    [Fact]
    public async Task GreaterThan_operator_compares_size()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "large.txt");
        File.WriteAllText(filePath, new string('x', 500));

        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "size", @operator = "greaterthan", value = "100" }
        }));

        var job = new FileJob { OriginalPath = filePath, CurrentPath = filePath, ContentPath = filePath };
        (await node.TransformAsync(job, TestRunContext.Live())).Should().HaveCount(1);
    }

    [Theory]
    [InlineData("greaterthan", "10MB", false, true)]
    [InlineData("greaterthan", "10 mb", false, true)]
    [InlineData("greaterthan", "0.01GB", false, true)]
    [InlineData("greaterthan", "199KB", true, true)]
    [InlineData("greaterthan", "200KB", false, true)]
    [InlineData("lessthan", "10MB", true, false)]
    [InlineData("lessthan", "204800.5", true, false)]
    [InlineData("lessthan", "204800", false, false)]
    public async Task Size_is_compared_as_a_number_of_bytes(string op, string value, bool smallPasses, bool largePasses)
    {
        using var dir = new TempDirectory();
        string small = CreateFileOfSize(dir, "small.bin", 200 * 1024);
        string large = CreateFileOfSize(dir, "large.bin", 20 * 1024 * 1024);
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[] { new { field = "size", @operator = op, value } }));

        bool smallPassed = (await node.TransformAsync(JobFor(small), TestRunContext.Live())).Any();
        bool largePassed = (await node.TransformAsync(JobFor(large), TestRunContext.Live())).Any();

        smallPassed.Should().Be(smallPasses, "a 200 KB file against size {0} {1}", op, value);
        largePassed.Should().Be(largePasses, "a 20 MB file against size {0} {1}", op, value);
    }

    [Theory]
    [InlineData("greaterthan", "2026-05-01", true)]
    [InlineData("lessthan", "2026-05-01", false)]
    [InlineData("greaterthan", "2026-05-01 14:30", false)]
    [InlineData("lessthan", "2026-05-01T14:30:00", true)]
    [InlineData("greaterthan", "2026-05-01T12:00:00Z", false)]
    [InlineData("lessthan", "2026-05-01T12:00:00Z", false)]
    [InlineData("greaterthan", "2026-05-01T13:30+02:00", true)]
    [InlineData("lessthan", "2026-05-01T12:00:00.5", true)]
    public async Task Date_is_compared_as_a_moment_in_time(string op, string value, bool passes)
    {
        using var dir = new TempDirectory();
        string file = CreateFileOfSize(dir, "noon.bin", 1);
        File.SetLastWriteTimeUtc(file, new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[] { new { field = "modifiedAt", @operator = op, value } }));

        (await node.TransformAsync(JobFor(file), TestRunContext.Live())).Any()
            .Should().Be(passes, "a file from 2026-05-01 12:00 UTC against modifiedAt {0} {1}", op, value);
    }

    [Theory]
    [InlineData("sizes", "greaterthan", "10", "*condition 2*field 'sizes'*extension, filename, size, createdAt, modifiedAt*example*")]
    [InlineData("size", "bigger", "10", "*condition 2*operator 'bigger'*equals, notequals*greaterthan, lessthan, matches*example*")]
    [InlineData("size", "greaterthan", "big", "*condition 2*'big'*KB, MB or GB*example*")]
    [InlineData("size", "lessthan", "", "*condition 2*''*KB, MB or GB*example*")]
    [InlineData("size", "lessthan", "10,5MB", "*condition 2*'10,5MB'*KB, MB or GB*example*")]
    [InlineData("size", "greaterthan", "10TB", "*condition 2*'10TB'*KB, MB or GB*example*")]
    [InlineData("size", "greaterthan", "99999999999999999999GB", "*condition 2*'99999999999999999999GB'*KB, MB or GB*example*")]
    [InlineData("modifiedAt", "greaterthan", "31.12.2010", "*condition 2*'31.12.2010'*2026-05-01*")]
    [InlineData("createdAt", "lessthan", "2026-13-01", "*condition 2*'2026-13-01'*2026-05-01*")]
    public void Condition_that_cannot_be_read_is_refused(string field, string op, string value, string message)
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);

        Action act = () => node.Configure(MakeConfig(new[]
        {
            new { field = "extension", @operator = "equals", value = ".jpg" },
            new { field, @operator = op, value },
        }));

        act.Should().Throw<NodeConfigurationException>().WithMessage(message);
    }

    [Theory]
    [InlineData("""{ "operator": "equals", "value": ".jpg" }""", "*condition 1*'field'*")]
    [InlineData("""{ "field": "extension", "value": ".jpg" }""", "*condition 1*'operator'*")]
    [InlineData("""{ "field": "extension", "operator": "equals" }""", "*condition 1*'value'*")]
    [InlineData("""{ "field": "size", "operator": "greaterthan", "value": 1000 }""", "*condition 1*'value'*")]
    [InlineData("""{ "field": null, "operator": "equals", "value": ".jpg" }""", "*condition 1*'field'*")]
    [InlineData("5", "*condition 1*")]
    [InlineData("null", "*condition 1*")]
    public void Condition_missing_a_part_is_refused(string condition, string message)
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);

        Action act = () => node.Configure(new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["conditions"] = JsonSerializer.Deserialize<JsonElement>($"[{condition}]"),
        });

        act.Should().Throw<NodeConfigurationException>().WithMessage(message);
    }

    [Fact]
    public async Task Conditions_saved_as_text_work_like_the_array()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig("""[{"field":"extension","operator":"equals","value":".jpg"}]"""));

        (await node.TransformAsync(JobFor(FakePath("a.jpg")), TestRunContext.Dry())).Should().HaveCount(1);
        (await node.TransformAsync(JobFor(FakePath("a.png")), TestRunContext.Dry())).Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an array")]
    [InlineData("{}")]
    public void Text_without_an_array_is_refused_like_a_missing_array(string conditions)
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        Action missing = () => node.Configure(new Dictionary<string, JsonElement>(StringComparer.Ordinal));
        string expected = missing.Should().Throw<NodeConfigurationException>().Which.Message;

        Action act = () => node.Configure(MakeConfig(conditions));

        act.Should().Throw<NodeConfigurationException>().Which.Message.Should().Be(expected);
    }

    [Fact]
    public async Task CreatedAt_field_with_dry_run_returns_min_date()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "createdAt", @operator = "greaterthan", value = "0001-01-01T00:00:00.0000000" }
        }));

        var job = new FileJob { OriginalPath = FakePath("a.txt"), CurrentPath = FakePath("a.txt"), ContentPath = FakePath("a.txt") };
        // In dry-run, createdAt returns DateTime.MinValue, so it should NOT be greater than MinValue
        (await node.TransformAsync(job, TestRunContext.Dry())).Should().BeEmpty();
    }

    [Fact]
    public async Task ModifiedAt_field_with_real_file_passes()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "recent.txt");
        File.WriteAllText(filePath, "data");

        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        node.Configure(MakeConfig(new[]
        {
            new { field = "modifiedAt", @operator = "greaterthan", value = "2000-01-01T00:00:00.0000000" }
        }));

        var job = new FileJob { OriginalPath = filePath, CurrentPath = filePath, ContentPath = filePath };
        (await node.TransformAsync(job, TestRunContext.Live())).Should().HaveCount(1);
    }

    [Fact]
    public void Invalid_regex_at_configure_throws()
    {
        var node = new FilterNode(NullLogger<FilterNode>.Instance);
        Action act = () => node.Configure(MakeConfig(new[]
        {
            new { field = "filename", @operator = "matches", value = "[invalid" }
        }));

        act.Should().Throw<NodeConfigurationException>().WithMessage("*Invalid regex*");
    }

    private static FileJob JobFor(string path) => new() { OriginalPath = path, CurrentPath = path, ContentPath = path };

    private static string CreateFileOfSize(TempDirectory dir, string name, long bytes)
    {
        string path = Path.Combine(dir.Path, name);
        using FileStream stream = File.Create(path);
        stream.SetLength(bytes);
        return path;
    }
}
