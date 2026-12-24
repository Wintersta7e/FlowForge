using System.Text.Json;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Pipeline;

public class PipelineCompatTests
{
    private const string InputId = "0c000000-0000-0000-0000-000000000001";
    private const string ConvertId = "0c000000-0000-0000-0000-000000000002";
    private const string ResizeId = "0c000000-0000-0000-0000-000000000003";
    private const string OutputId = "0c000000-0000-0000-0000-000000000004";
    private const string RenameId = "0c000000-0000-0000-0000-000000000005";
    private const string CompressId = "0c000000-0000-0000-0000-000000000006";
    private const string SecondOutputId = "0c000000-0000-0000-0000-000000000007";
    private const string FilterId = "0c000000-0000-0000-0000-000000000008";

    private const string UnconnectedRenameVersion1 = $$"""
        {
          "name": "Copy beside an unconnected rename",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenameAddAffix", "config": { "prefix": "new_" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string TwoOutputsVersion1 = $$"""
        {
          "name": "Copy to two folders",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } },
            { "id": "{{SecondOutputId}}", "typeKey": "FolderOutput", "config": { "path": "out2" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{OutputId}}" },
            { "fromNode": "{{InputId}}", "toNode": "{{SecondOutputId}}" }
          ]
        }
        """;

    private const string ResizeVersion1 = $$"""
        {
          "name": "Resize",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ResizeId}}", "typeKey": "ImageResize", "config": { "width": 640 } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ResizeId}}" },
            { "fromNode": "{{ResizeId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ResizeWithoutVersion = $$"""
        {
          "name": "Resize",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ResizeId}}", "typeKey": "ImageResize", "config": { "width": 640 } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ResizeId}}" },
            { "fromNode": "{{ResizeId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ConvertToTiffVersion1 = $$"""
        {
          "name": "Convert to TIFF",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ConvertId}}", "typeKey": "ImageConvert", "config": { "format": "TIFF" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ConvertId}}" },
            { "fromNode": "{{ConvertId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string CopyVersion1 = $$"""
        {
          "name": "Copy",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string RenameVersion1 = $$"""
        {
          "name": "Rename",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenameAddAffix", "config": { "prefix": "new_" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string AffixWithColonVersion1 = $$"""
        {
          "name": "Rename with a colon",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenameAddAffix", "config": { "prefix": "12:30 " } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string RegexWithColonVersion1 = $$"""
        {
          "name": "Regex with a colon",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenameRegex", "config": { "pattern": "_", "replacement": ":" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string MoveVersion1 = $$"""
        {
          "name": "Move",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out", "mode": "move" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string CompressToWebpVersion1 = $$"""
        {
          "name": "Compress to WebP",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{CompressId}}", "typeKey": "ImageCompress", "config": { "quality": 80, "format": "webp" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{CompressId}}" },
            { "fromNode": "{{CompressId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ResizeWithDpiVersion1 = $$"""
        {
          "name": "Resize for print",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ResizeId}}", "typeKey": "ImageResize", "config": { "width": 640, "dpi": 300 } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ResizeId}}" },
            { "fromNode": "{{ResizeId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ResizeToExactVersion1 = $$"""
        {
          "name": "Resize to an exact size",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ResizeId}}", "typeKey": "ImageResize", "config": { "width": 640, "height": 480, "mode": "exact" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ResizeId}}" },
            { "fromNode": "{{ResizeId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ResizeWithHugeDpiVersion1 = $$"""
        {
          "name": "Resize for a poster",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ResizeId}}", "typeKey": "ImageResize", "config": { "width": 640, "dpi": 70000 } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ResizeId}}" },
            { "fromNode": "{{ResizeId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ResizeToCoverVersion1 = $$"""
        {
          "name": "Resize to cover a size",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ResizeId}}", "typeKey": "ImageResize", "config": { "width": 640, "height": 480, "mode": "min" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ResizeId}}" },
            { "fromNode": "{{ResizeId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string CompressToTiffVersion1 = $$"""
        {
          "name": "Compress to TIFF",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{CompressId}}", "typeKey": "ImageCompress", "config": { "quality": 80, "format": "tiff" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{CompressId}}" },
            { "fromNode": "{{CompressId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ConvertToBmpVersion1 = $$"""
        {
          "name": "Convert to BMP",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ConvertId}}", "typeKey": "ImageConvert", "config": { "format": "bmp" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ConvertId}}" },
            { "fromNode": "{{ConvertId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string ConvertToJpegVersion1 = $$"""
        {
          "name": "Convert to JPG",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{ConvertId}}", "typeKey": "ImageConvert", "config": { "format": "jpg" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{ConvertId}}" },
            { "fromNode": "{{ConvertId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string FilterBySizeWithUnitVersion1 = $$"""
        {
          "name": "Large files",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{FilterId}}", "typeKey": "Filter", "config": { "conditions": [ { "field": "size", "operator": "greaterThan", "value": "10MB" } ] } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{FilterId}}" },
            { "fromNode": "{{FilterId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string PatternWithFolderVersion1 = $$"""
        {
          "name": "Pattern with a folder",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenamePattern", "config": { "pattern": "new/{name}{ext}" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string PatternWithUnknownPartVersion1 = $$"""
        {
          "name": "Pattern with a misspelled part",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenamePattern", "config": { "pattern": "{dat}_{name}{ext}" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string PatternWithPhotoDateVersion1 = $$"""
        {
          "name": "Pattern with a value of the photo",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenamePattern", "config": { "pattern": "{meta:EXIF:DateTaken}{ext}" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string PatternWithOneLetterVersion1 = $$"""
        {
          "name": "Pattern with a date of one letter",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenamePattern", "config": { "pattern": "{date:d}_{name}{ext}" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string RegexWithFolderVersion1 = $$"""
        {
          "name": "Replacement with a folder",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{RenameId}}", "typeKey": "RenameRegex", "config": { "pattern": "x$", "replacement": "new/x", "scope": "fullpath" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
            { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string StructureWithoutBaseVersion1 = $$"""
        {
          "name": "Folders kept without a base folder",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out", "preserveStructure": true } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private const string OutputBelowInputVersion1 = $$"""
        {
          "name": "Output below the input",
          "version": "1.0",
          "nodes": [
            { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in", "recursive": true } },
            { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "in/out" } }
          ],
          "connections": [
            { "fromNode": "{{InputId}}", "toNode": "{{OutputId}}" }
          ]
        }
        """;

    private readonly ITestOutputHelper _output;

    public PipelineCompatTests(ITestOutputHelper output) => _output = output;

    /// <summary>One older-version file per compatibility entry, keyed "code|node type" or "code|graph".</summary>
    internal static IReadOnlyDictionary<string, string> FixtureByEntry { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["tiff-output-lzw|ImageConvert"] = ConvertToTiffVersion1,
        ["tiff-output-lzw|ImageResize"] = ResizeVersion1,
        ["output-name-collision-suffix|graph"] = CopyVersion1,
        ["source-files-unchanged|graph"] = ResizeVersion1,
        ["rename-collision-at-output|graph"] = RenameVersion1,
        ["move-after-all-deliveries|FolderOutput"] = MoveVersion1,
        ["compress-override-renames|ImageCompress"] = CompressToWebpVersion1,
        ["compress-webp-lossy|ImageCompress"] = CompressToWebpVersion1,
        ["image-input-refused|graph"] = ResizeVersion1,
        ["jpeg-alpha-flattened|graph"] = ConvertToJpegVersion1,
        ["image-unchanged-kept|graph"] = ConvertToJpegVersion1,
        ["resize-max-never-enlarges|ImageResize"] = ResizeVersion1,
        ["resize-min-covers|ImageResize"] = ResizeToCoverVersion1,
        ["resize-dpi-per-inch|ImageResize"] = ResizeWithDpiVersion1,
        ["resize-mode-unknown|ImageResize"] = ResizeToExactVersion1,
        ["resize-dpi-out-of-range|ImageResize"] = ResizeWithHugeDpiVersion1,
        ["compress-format-invalid|ImageCompress"] = CompressToTiffVersion1,
        ["convert-format-unsupported|ImageConvert"] = ConvertToBmpVersion1,
        ["filter-reads-sizes-and-dates|Filter"] = FilterBySizeWithUnitVersion1,
        ["pattern-makes-folders|RenamePattern"] = PatternWithFolderVersion1,
        ["pattern-makes-folders|RenameRegex"] = RegexWithFolderVersion1,
        ["pattern-part-refused|RenamePattern"] = PatternWithUnknownPartVersion1,
        ["typed-character-refused|RenameRegex"] = RegexWithColonVersion1,
        ["typed-character-refused|RenameAddAffix"] = AffixWithColonVersion1,
        ["pattern-characters-replaced|RenamePattern"] = PatternWithPhotoDateVersion1,
        ["pattern-one-letter-date|RenamePattern"] = PatternWithOneLetterVersion1,
        ["picture-dates-kept|graph"] = ResizeVersion1,
        ["structure-kept-without-base|FolderOutput"] = StructureWithoutBaseVersion1,
        ["results-left-out|graph"] = OutputBelowInputVersion1,
        ["graph-runs-along-connections|graph"] = UnconnectedRenameVersion1,
    };

    [Fact]
    public async Task Version_1_0_file_with_branches_yields_the_routing_notice_and_a_chain_does_not()
    {
        using var dir = new TempDirectory();

        PipelineGraph branching = await LoadAsync(dir, TwoOutputsVersion1);
        PipelineGraph chain = await LoadAsync(dir, CopyVersion1);

        string[] branchingCodes = branching.LoadNotices.Select(n => n.Code).ToArray();
        string[] chainCodes = chain.LoadNotices.Select(n => n.Code).ToArray();
        _output.WriteLine($"[compat] two outputs: {string.Join(", ", branchingCodes)}; chain: {string.Join(", ", chainCodes)}");
        branchingCodes.Should().Contain("graph-runs-along-connections");
        chainCodes.Should().NotContain("graph-runs-along-connections");
    }

    [Fact]
    public async Task Each_compat_entry_has_a_fixture_that_yields_its_code()
    {
        using var dir = new TempDirectory();
        var failures = new List<string>();
        int covered = 0;

        foreach (CompatEntry entry in CompatTable.Entries)
        {
            string key = $"{entry.Code}|{entry.TypeKey ?? "graph"}";
            if (!FixtureByEntry.TryGetValue(key, out string? json))
            {
                failures.Add($"{key}: no fixture");
                continue;
            }

            PipelineGraph graph = await LoadAsync(dir, json);
            bool yielded = entry.TypeKey is null
                ? graph.LoadNotices.Contains(new CompatNotice(entry.Code, null, null, entry.Message))
                : graph.Nodes
                    .Where(node => string.Equals(node.TypeKey, entry.TypeKey, StringComparison.Ordinal))
                    .Any(node => graph.LoadNotices.Contains(new CompatNotice(entry.Code, node.Id, node.TypeKey, entry.Message)));
            if (yielded)
            {
                covered++;
            }
            else
            {
                failures.Add($"{key}: the fixture yields no notice with that code and node");
            }
        }

        _output.WriteLine($"[compat] covered={covered} entries={CompatTable.Entries.Count}");
        CompatTable.Entries.Should().NotBeEmpty();
        failures.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{ "field": "size", "operator": "greaterthan", "value": "10MB" }""", true)]
    [InlineData("""{ "field": "size", "operator": "greaterthan", "value": "big" }""", true)]
    [InlineData("""{ "field": "modifiedAt", "operator": "lessthan", "value": "2026-05-01" }""", true)]
    [InlineData("""{ "field": "sizes", "operator": "equals", "value": "1" }""", true)]
    [InlineData("""{ "field": "extension", "operator": "is", "value": ".jpg" }""", true)]
    [InlineData("""{ "field": "size", "operator": "greaterthan", "value": "1000" }""", false)]
    [InlineData("""{ "field": "size", "operator": "equals", "value": "10MB" }""", false)]
    [InlineData("""{ "field": "extension", "operator": "equals", "value": ".jpg" }""", false)]
    [InlineData("""{ "field": "size", "operator": "greaterthan" }""", false)]
    [InlineData("5", false)]
    public async Task Version_1_0_filter_yields_a_notice_only_when_it_ran_and_now_reads_differently(string condition, bool expected)
    {
        using var dir = new TempDirectory();
        string json = FilterBySizeWithUnitVersion1.Replace(
            """{ "field": "size", "operator": "greaterThan", "value": "10MB" }""", condition, StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Any(n => string.Equals(n.Code, "filter-reads-sizes-and-dates", StringComparison.Ordinal))
            .Should().Be(expected, "the condition is {0}", condition);
    }

    [Theory]
    [InlineData("""{ "width": 640 }""", true)]
    [InlineData("""{ "width": 640, "mode": "Max" }""", true)]
    [InlineData("""{ "width": 640, "mode": "exact" }""", true)]
    [InlineData("""{ "width": 640, "mode": "max", "maintainAspect": true }""", true)]
    [InlineData("""{ "width": 640, "mode": "max", "maintainAspect": false }""", false)]
    [InlineData("""{ "width": 640, "mode": "min" }""", false)]
    [InlineData("""{ "width": 640, "mode": "crop" }""", false)]
    [InlineData("""{ "width": 640, "mode": "pad" }""", false)]
    [InlineData("""{ "width": 640, "mode": "stretch" }""", false)]
    public async Task Version_1_0_resize_yields_the_never_enlarges_notice_only_when_it_runs_as_max(string config, bool expected)
    {
        using var dir = new TempDirectory();
        string json = ResizeVersion1.Replace("""{ "width": 640 }""", config, StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Any(n => string.Equals(n.Code, "resize-max-never-enlarges", StringComparison.Ordinal))
            .Should().Be(expected, "the config is {0}", config);
    }

    // Every refusal that stops a file which ran before, and nothing for a file that runs as it did.
    [Theory]
    [InlineData("ImageResize", """{ "width": 640, "mode": "exact" }""", "resize-mode-unknown")]
    [InlineData("ImageResize", """{ "width": 640, "mode": "exact", "maintainAspect": false }""", "resize-mode-unknown")]
    [InlineData("ImageResize", """{ "width": 640, "mode": 5 }""", "resize-mode-unknown")]
    [InlineData("ImageResize", """{ "width": 640, "mode": "Stretch", "dpi": 300 }""", null)]
    [InlineData("ImageResize", """{ "width": 640, "mode": "" }""", null)]
    [InlineData("ImageResize", """{ "width": 640, "dpi": -1 }""", "resize-dpi-out-of-range")]
    [InlineData("ImageResize", """{ "width": 640, "dpi": 65536 }""", "resize-dpi-out-of-range")]
    [InlineData("ImageResize", """{ "width": 640, "dpi": "300" }""", "resize-dpi-out-of-range")]
    [InlineData("ImageResize", """{ "width": 640, "dpi": 72.5 }""", null)]
    [InlineData("ImageResize", """{ "width": 640, "dpi": 0 }""", null)]
    [InlineData("ImageResize", """{ "width": 640, "dpi": 65535 }""", null)]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "bmp" }""", "compress-format-invalid")]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "JPEG" }""", null)]
    [InlineData("ImageCompress", """{ "quality": 80 }""", null)]
    [InlineData("ImageConvert", """{ "format": "BMP" }""", "convert-format-unsupported")]
    [InlineData("ImageConvert", """{ "format": "gif" }""", null)]
    [InlineData("ImageConvert", """{ "format": "Tiff" }""", null)]
    public async Task Version_1_0_image_step_is_told_of_a_refusal_only_when_it_ran_before(string typeKey, string config, string? expected)
    {
        string[] codes = ["resize-mode-unknown", "resize-dpi-out-of-range", "compress-format-invalid", "convert-format-unsupported"];
        using var dir = new TempDirectory();
        string json = ResizeVersion1
            .Replace("\"ImageResize\"", $"\"{typeKey}\"", StringComparison.Ordinal)
            .Replace("""{ "width": 640 }""", config, StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Where(n => codes.Contains(n.Code, StringComparer.Ordinal)).Select(n => n.Code)
            .Should().Equal(expected is null ? [] : [expected]);
        graph.LoadNotices.Where(n => n.Code is "resize-dpi-per-inch" or "compress-override-renames")
            .Should().NotContain(_ => expected != null, "what a refused value would do is beside the point");
        JsonElement.DeepEquals(JsonSerializer.SerializeToElement(graph.Nodes[1].Config), JsonSerializer.Deserialize<JsonElement>(config))
            .Should().BeTrue("loading changes no setting");
    }

    [Theory]
    [InlineData("ImageCompress", """{ "quality": 80 }""", "compress-webp-lossy")]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "" }""", "compress-webp-lossy")]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "WebP" }""", "compress-webp-lossy")]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "png" }""", null)]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "tiff" }""", null)]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "jpeg" }""", "jpeg-alpha-flattened")]
    [InlineData("ImageConvert", """{ "format": "JPG" }""", "jpeg-alpha-flattened")]
    [InlineData("ImageConvert", """{ "format": "webp" }""", null)]
    [InlineData("ImageConvert", """{ "format": "png" }""", null)]
    public async Task Version_1_0_image_step_is_told_what_its_pictures_lose_only_when_it_writes_that_format(string typeKey, string config, string? expected)
    {
        string[] codes = ["compress-webp-lossy", "jpeg-alpha-flattened"];
        using var dir = new TempDirectory();
        string json = ResizeVersion1
            .Replace("\"ImageResize\"", $"\"{typeKey}\"", StringComparison.Ordinal)
            .Replace("""{ "width": 640 }""", config, StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Select(n => n.Code).Where(code => codes.Contains(code, StringComparer.Ordinal)).Should().Equal(expected is null ? [] : [expected]);
    }

    [Theory]
    [InlineData("ImageResize", """{ "width": 640 }""", "RenameRegex", true)]
    [InlineData("ImageResize", """{ "width": 640 }""", "RenamePattern", true)]
    [InlineData("ImageResize", """{ "width": 640 }""", "RenameAddAffix", false)]
    [InlineData("ImageCompress", """{ "quality": 80 }""", "RenameRegex", true)]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "webp" }""", "RenameRegex", false)]
    [InlineData("ImageConvert", """{ "format": "png" }""", "RenameRegex", false)]
    public async Task Version_1_0_step_that_keeps_the_format_can_write_jpg_only_after_a_rename(string typeKey, string config, string renameKey, bool expected)
    {
        using var dir = new TempDirectory();
        string image = $$"""{ "id": "{{ResizeId}}", "typeKey": "{{typeKey}}", "config": {{config}} }""";
        string json = RenameVersion1
            .Replace("\"RenameAddAffix\"", $"\"{renameKey}\"", StringComparison.Ordinal)
            .Replace("\"nodes\": [", $"\"nodes\": [ {image},", StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Any(n => string.Equals(n.Code, "jpeg-alpha-flattened", StringComparison.Ordinal)).Should().Be(expected);
        graph.LoadNotices.Count(n => string.Equals(n.Code, "image-input-refused", StringComparison.Ordinal)).Should().Be(1, "it is about the whole file");
    }

    [Theory]
    [InlineData("""{ "width": 640, "height": 480, "mode": "Min" }""", true)]
    [InlineData("""{ "width": 640, "mode": "min" }""", false)]
    [InlineData("""{ "width": 640, "height": 480, "mode": "min", "maintainAspect": false }""", false)]
    [InlineData("""{ "width": 640, "height": 480, "mode": "max" }""", false)]
    public async Task Version_1_0_resize_yields_the_min_notice_only_when_two_sides_could_be_missed(string config, bool expected)
    {
        using var dir = new TempDirectory();
        string json = ResizeVersion1.Replace("""{ "width": 640 }""", config, StringComparison.Ordinal);

        (await LoadAsync(dir, json)).LoadNotices.Any(n => string.Equals(n.Code, "resize-min-covers", StringComparison.Ordinal)).Should().Be(expected);
    }

    [Theory]
    [InlineData("ImageConvert", """{ "format": "jpg" }""", true)]
    [InlineData("ImageConvert", """{ "format": "TIFF" }""", true)]
    [InlineData("ImageConvert", """{ "format": "bmp" }""", false)]
    [InlineData("ImageConvert", "{ }", false)]
    [InlineData("ImageResize", """{ "width": 640 }""", true)]
    [InlineData("ImageResize", """{ "height": 480, "mode": "crop", "dpi": 300 }""", true)]
    [InlineData("ImageResize", """{ "width": 640, "mode": "exact" }""", false)]
    [InlineData("ImageResize", """{ "width": 640, "dpi": 70000 }""", false)]
    [InlineData("ImageResize", "{ }", false)]
    [InlineData("ImageCompress", """{ "quality": 80, "format": "jpg" }""", false)]
    public async Task Version_1_0_file_hears_of_unchanged_pictures_only_when_a_step_can_meet_one(string typeKey, string config, bool expected)
    {
        using var dir = new TempDirectory();
        string json = ResizeVersion1
            .Replace("\"ImageResize\"", $"\"{typeKey}\"", StringComparison.Ordinal)
            .Replace("""{ "width": 640 }""", config, StringComparison.Ordinal);

        (await LoadAsync(dir, json)).LoadNotices.Count(n => string.Equals(n.Code, "image-unchanged-kept", StringComparison.Ordinal)).Should().Be(expected ? 1 : 0);
    }

    [Theory]
    [InlineData("RenamePattern", "{ \"pattern\": \"{date:yyyy/MM}{ext}\" }", true)]
    [InlineData("RenamePattern", "{ \"pattern\": \"{name}{meta:a/b}{ext}\" }", false)]
    [InlineData("RenameRegex", "{ \"pattern\": \"x\", \"replacement\": \"a\\\\b\", \"scope\": \"fullpath\" }", true)]
    [InlineData("RenameRegex", "{ \"pattern\": \"x\", \"replacement\": \"a/b\" }", false)]
    [InlineData("RenameRegex", "{ \"pattern\": \"x\", \"replacement\": \"$1$1\", \"scope\": \"fullpath\" }", false)]
    public async Task Version_1_0_rename_yields_the_folder_notice_only_for_a_typed_separator(string typeKey, string config, bool expected)
    {
        using var dir = new TempDirectory();
        string json = RenameVersion1.Replace("RenameAddAffix", typeKey, StringComparison.Ordinal).Replace("{ \"prefix\": \"new_\" }", config, StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Any(n => string.Equals(n.Code, "pattern-makes-folders", StringComparison.Ordinal)).Should().Be(expected);
    }

    [Theory]
    [InlineData("RenameAddAffix", "{ \"suffix\": \"?\" }", true)]
    [InlineData("RenameAddAffix", "{ \"suffix\": \" (1)\" }", false)]
    [InlineData("RenameRegex", "{ \"pattern\": \"x\", \"replacement\": \"$1|${n}\" }", true)]
    [InlineData("RenameRegex", "{ \"pattern\": \"x\", \"replacement\": \"$1_${n}\" }", false)]
    [InlineData("RenameRegex", "{ \"pattern\": \"^D:\", \"replacement\": \"E:\", \"scope\": \"fullpath\" }", false)]
    [InlineData("RenameRegex", "{ \"pattern\": \"^D:\", \"replacement\": \"E:\" }", true)]
    public async Task Version_1_0_rename_hears_of_a_typed_character_that_is_refused_now(string typeKey, string config, bool expected)
    {
        using var dir = new TempDirectory();
        string json = RenameVersion1.Replace("RenameAddAffix", typeKey, StringComparison.Ordinal).Replace("{ \"prefix\": \"new_\" }", config, StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Any(n => string.Equals(n.Code, "typed-character-refused", StringComparison.Ordinal)).Should().Be(expected);
    }

    // A pattern that never ran, or runs as it did, gets none.
    [Theory]
    [InlineData("{name}_{counter:000}{date:yyyy-MM-dd}{ext}", null)]
    [InlineData("{dat}{ext}", "pattern-part-refused")]
    [InlineData("{name{ext}", "pattern-part-refused")]
    [InlineData("{name:5}{ext}", "pattern-part-refused")]
    [InlineData("{date:YYYY}{ext}", "pattern-part-refused")]
    [InlineData("{date:yyyy-mm}{ext}", "pattern-part-refused")]
    [InlineData("{counter:abc}{ext}", "pattern-part-refused")]
    [InlineData("{name}:{ext}", "pattern-part-refused")]
    [InlineData("{date:J}{ext}", null)]
    [InlineData("{date:%}_{dat}{ext}", null)]
    [InlineData("{counter:Q}{ext}", null)]
    [InlineData("{meta:EXIF:CameraModel}{ext}", "pattern-characters-replaced")]
    [InlineData("{date:yyyy HH:mm}{ext}", "pattern-part-refused")]
    [InlineData("{date:t}{ext}", "pattern-part-refused")]
    [InlineData("{date:yyyy:MM}{ext}", "pattern-characters-replaced")]
    [InlineData("{counter:0':'0}{ext}", "pattern-characters-replaced")]
    [InlineData("{meta:File:SizeBytes}{ext}", null)]
    [InlineData("{date:M}{ext}", "pattern-one-letter-date")]
    public async Task Version_1_0_pattern_yields_one_notice_only_when_it_ran_and_now_does_not_or_differently(string pattern, string? expected)
    {
        using var dir = new TempDirectory();

        PipelineGraph graph = await LoadAsync(dir, PatternWithFolderVersion1.Replace("new/{name}{ext}", pattern, StringComparison.Ordinal));

        graph.LoadNotices.Select(n => n.Code).Where(code => code.StartsWith("pattern-", StringComparison.Ordinal)).Should().Equal(expected is null ? [] : [expected]);
    }

    [Theory]
    [InlineData("\"recursive\": true", "in/out", true)]
    [InlineData("\"recursive\": false", "in/out", false)]
    [InlineData("\"recursive\": true", "in", false)]
    [InlineData("\"recursive\": true", "in2/out", false)]
    public async Task Version_1_0_file_hears_of_results_left_out_only_when_it_read_them(string recursive, string output, bool expected)
    {
        using var dir = new TempDirectory();
        string json = OutputBelowInputVersion1.Replace("\"recursive\": true", recursive, StringComparison.Ordinal).Replace("in/out", output, StringComparison.Ordinal);

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Any(n => string.Equals(n.Code, "results-left-out", StringComparison.Ordinal)).Should().Be(expected);
    }

    [Fact]
    public async Task Version_1_0_file_without_an_image_step_hears_nothing_of_pictures()
    {
        using var dir = new TempDirectory();

        (await LoadAsync(dir, RenameVersion1)).LoadNotices.Select(n => n.Code).Should().NotContain("image-input-refused").And.NotContain("jpeg-alpha-flattened").And.NotContain("image-unchanged-kept").And.NotContain("picture-dates-kept");
    }

    // The window shows them to people who never saw the file from inside.
    [Fact]
    public void Sentences_use_the_words_of_the_window()
    {
        foreach (CompatEntry entry in CompatTable.Entries)
        {
            _output.WriteLine($"{entry.Code}|{entry.TypeKey ?? "graph"}: {entry.Message}");
            entry.Message.Should().NotMatchRegex(@"(?i)\bnodes?\b|transforms?\b|connections?\b|deliver|'|_format_|\bconfig").And.EndWith(".");
            if (entry.TypeKey is null)
            {
                entry.Message.Should().NotContainEquivalentOf("this step", "a change to the whole pipeline has no step in front of it");
            }
        }

        CompatTable.Entries.Where(entry => string.Equals(entry.Code, "tiff-output-lzw", StringComparison.Ordinal)).Select(entry => entry.Message)
            .Distinct(StringComparer.Ordinal).Should().ContainSingle("steps that changed alike share one line");
    }

    [Fact]
    public async Task Version_less_file_yields_the_same_notices_as_version_1_0()
    {
        using var dir = new TempDirectory();

        PipelineGraph withVersion = await LoadAsync(dir, ResizeVersion1);
        PipelineGraph withoutVersion = await LoadAsync(dir, ResizeWithoutVersion);

        _output.WriteLine($"notices={withoutVersion.LoadNotices.Count}");
        withoutVersion.LoadNotices.Should().NotBeEmpty();
        withoutVersion.LoadNotices.Select(n => (n.Code, n.NodeId))
            .Should().Equal(withVersion.LoadNotices.Select(n => (n.Code, n.NodeId)));
    }

    [Fact]
    public async Task Unknown_or_non_string_version_is_refused()
    {
        using var dir = new TempDirectory();
        (string VersionJson, string Named)[] cases = [("\"9.9\"", "9.9"), ("2", "2")];

        foreach ((string versionJson, string named) in cases)
        {
            string json = $$"""
                {
                  "name": "Future",
                  "version": {{versionJson}},
                  "nodes": [ { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } } ],
                  "connections": []
                }
                """;

            Func<Task> act = () => LoadAsync(dir, json);

            await act.Should().ThrowAsync<PipelineLoadException>($"version {versionJson} is not one this build reads")
                .WithMessage($"*{named}*");
        }
    }

    [Fact]
    public async Task File_with_two_nodes_sharing_an_id_is_refused_naming_their_type()
    {
        using var dir = new TempDirectory();

        // A node block copied without changing its id.
        string json = $$"""
            {
              "name": "Copied node",
              "version": "1.0",
              "nodes": [
                { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
                { "id": "{{RenameId}}", "typeKey": "RenameAddAffix", "config": { "prefix": "new_" } },
                { "id": "{{RenameId}}", "typeKey": "RenameAddAffix", "config": { "suffix": "_old" } },
                { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
              ],
              "connections": [
                { "fromNode": "{{InputId}}", "toNode": "{{RenameId}}" },
                { "fromNode": "{{RenameId}}", "toNode": "{{OutputId}}" }
              ]
            }
            """;

        Func<Task> act = () => LoadAsync(dir, json);

        string message = (await act.Should().ThrowAsync<PipelineLoadException>()).Which.Message;
        _output.WriteLine($"[duplicate-id] {message}");
        message.Should().Contain("RenameAddAffix").And.Contain(RenameId);
    }

    [Fact]
    public async Task Current_version_file_has_no_notices()
    {
        using var dir = new TempDirectory();
        string json = $$"""
            {
              "name": "Current",
              "version": "{{KnownVersions.Current}}",
              "nodes": [
                { "id": "{{InputId}}", "typeKey": "FolderInput", "config": { "path": "in" } },
                { "id": "{{ResizeId}}", "typeKey": "ImageResize", "config": { "width": 640 } },
                { "id": "{{OutputId}}", "typeKey": "FolderOutput", "config": { "path": "out" } }
              ],
              "connections": [
                { "fromNode": "{{InputId}}", "toNode": "{{ResizeId}}" },
                { "fromNode": "{{ResizeId}}", "toNode": "{{OutputId}}" }
              ]
            }
            """;

        PipelineGraph graph = await LoadAsync(dir, json);

        graph.LoadNotices.Should().BeEmpty();
    }

    [Fact]
    public async Task Saving_a_loaded_version_1_0_pipeline_writes_the_current_version()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "saved.ffpipe");
        await File.WriteAllTextAsync(path, ResizeVersion1);
        PipelineGraph graph = await PipelineSerializer.LoadAsync(path);

        await PipelineSerializer.SaveAsync(graph, path);

        using (var written = JsonDocument.Parse(await File.ReadAllTextAsync(path)))
        {
            written.RootElement.GetProperty("version").GetString().Should().Be(KnownVersions.Current);
        }

        PipelineGraph reloaded = await PipelineSerializer.LoadAsync(path);
        reloaded.LoadNotices.Should().BeEmpty();
    }

    private static async Task<PipelineGraph> LoadAsync(TempDirectory dir, string json)
    {
        string path = Path.Combine(dir.Path, $"{Guid.NewGuid():N}.ffpipe");
        await File.WriteAllTextAsync(path, json);
        return await PipelineSerializer.LoadAsync(path);
    }
}
