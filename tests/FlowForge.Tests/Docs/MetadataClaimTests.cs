using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Docs;

/// <summary>
/// Only Remove Metadata removes metadata; behind any other step a photo's position goes wherever its copies go. A
/// document that says FlowForge as such, or another step, removes it could make someone publish where they live. So a
/// claim must name the step in its own sentence or table row, or stand under the step's own heading.
/// </summary>
public partial class MetadataClaimTests
{
    private const string Data = @"\b(meta-?data|exif|gps|geo-?tags?|location\s+(data|information)|camera\s+(data|details))\b";

    private const string Remove = @"\b(strip|remov|delet|eras|clear|wip|scrub|discard|clean|anonymi[sz])(s|es|e|ed|ped|ping|ing|al|ion)?\b";

    private const string Denial = @"\b(no|not|never|nothing|none|neither|nor|cannot)\b|n['’]t\b";

    private const string StepName = "Remove Metadata";

    private static readonly string[] Documents = ["README.md", "docs/USER_GUIDE.md", "samples/README.md"];

    private readonly ITestOutputHelper _output;

    public MetadataClaimTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Docs_say_metadata_is_removed_only_by_the_step_that_does_it()
    {
        var mismatches = new List<string>();
        int scanned = 0;
        foreach (string document in Documents)
        {
            string text = File.ReadAllText(RepoRoot.Combine(document.Split('/')));
            scanned += Clause().Count(text);
            foreach (Match claim in RemovalClaims(text))
            {
                int line = text.AsSpan(0, claim.Index).Count('\n') + 1;
                mismatches.Add($"{document}:{line}: says '{claim.Value.Trim()}', but does not name the step that does it");
            }
        }

        ClaimCheck.Report(_output, "metadata", scanned, Documents.Length, mismatches);
    }

    [Theory]
    [InlineData("I use it to strip\nmetadata before sharing.")]
    [InlineData("Image Compress removes EXIF data and never changes the input folder.")]
    [InlineData("It does not need the internet, and it deletes the GPS position.")]
    [InlineData("Location data is removed from every copy.")]
    [InlineData("- Metadata stripping")]
    [InlineData("The copies are metadata-free.")]
    [InlineData("Copies are free of location data.")]
    [InlineData("Photos are saved without their GPS position.")]
    [InlineData("Remove Metadata is a step. Image Compress removes EXIF data.")]
    [InlineData("| Remove Metadata | Cleans a photo |\n| Image Compress | Removes EXIF data |")]
    [InlineData("### Remove Metadata (Process)\n\nRemoves EXIF data.\n\n### Image Compress (Process)\n\nRemoves EXIF data.")]
    [InlineData("Web Export removes metadata.")]
    public void A_claim_of_removal_is_found(string text) => RemovalClaims(text).Should().NotBeEmpty();

    [Theory]
    [InlineData("FlowForge does not remove metadata.")]
    [InlineData("No step strips EXIF or location data.")]
    [InlineData("It removes no metadata.")]
    [InlineData("Metadata is not removed, and neither is the GPS position.")]
    [InlineData("The copies are not free of metadata.")]
    [InlineData("All three versions keep the photo's metadata, including its GPS position.")]
    [InlineData("Metadata Extract reads EXIF data. A move removes the original.")]
    [InlineData("Add Remove Metadata to strip the GPS position.")]
    [InlineData("The Remove Metadata step deletes EXIF data, and it deletes the location data too.")]
    [InlineData("| Remove Metadata | Removes location data. Strips EXIF data. |")]
    [InlineData("### Remove Metadata (Process)\n\nRemoves EXIF data.\n\n- Strips GPS data.")]
    [InlineData("See Remove Metadata for the settings.")]
    public void A_denial_the_step_itself_or_another_subject_passes(string text) => RemovalClaims(text).Should().BeEmpty();

    // The owner of the claim: the steps that write a new picture file. A TIFF copy loses position, camera and date
    // as a side effect of the format; that is no way to clean a photo, since its title and other texts stay.
    [Theory]
    [InlineData("ImageResize", "", true)]
    [InlineData("ImageCompress", "", true)]
    [InlineData("ImageConvert", "jpg", true)]
    [InlineData("ImageConvert", "png", true)]
    [InlineData("ImageConvert", "webp", true)]
    [InlineData("ImageConvert", "tiff", false)]
    [InlineData("MetadataRemove", "", false)]
    public async Task Every_other_image_step_keeps_the_position_of_a_photo(string typeKey, string format, bool kept)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTaggedImage(Path.Combine(input, "photo.jpg"), 40, 30, latitudeRef: "N");

        object config = typeKey switch
        {
            "ImageResize" => new { width = 20 },
            "ImageCompress" => new { quality = 80 },
            "MetadataRemove" => new { },
            _ => new { format },
        };
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, filter = "*.jpg" })
            .AddTransform(typeKey, config)
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "copy" })
            .Build();
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);
        await runner.RunAsync(graph);

        string copy = System.IO.Directory.GetFiles(dir.OutputPath).Single();
        string? position = ImageMetadataReader.ReadMetadata(copy).OfType<GpsDirectory>().FirstOrDefault()?.GetString(GpsDirectory.TagLatitudeRef);
        position.Should().Be(kept ? "N" : null);
    }

    // Judged clause by clause: "never changes the input" must not excuse "removes EXIF data" beside it.
    private static List<Match> RemovalClaims(string text) =>
        Clause().Matches(WithoutTheStep(text)).Where(clause => Removal().IsMatch(clause.Value) && !DenialWord().IsMatch(clause.Value)).ToList();

    // Blanks out what may claim it, and every other mention of the name, which is no claim. All else keeps its place.
    private static string WithoutTheStep(string text) =>
        OwnPassage().Replace(text, passage => string.Concat(passage.Value.Select(c => c is '\n' ? c : '.')));

    [GeneratedRegex(@"(?:(?!\band\b|\bbut\b|\r?\n\s*\r?\n|\r?\n\s*[-*#|]|[.,;:!?|])[\s\S])+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Clause();

    // The section under the step's heading, a table row that begins with the step, or a sentence that names it.
    [GeneratedRegex($@"^\#+\ {StepName}\b[\s\S]*?(?=^\#|\z)|^\|\s*{StepName}\s*\|.*$|(?:(?!\r?\n\s*\r?\n|\r?\n\s*[-*\#|]|[.!?|])[\s\S])*\b{StepName}\b(?:(?!\r?\n\s*\r?\n|\r?\n\s*[-*\#|]|[.!?|])[\s\S])*", RegexOptions.CultureInvariant | RegexOptions.Multiline, matchTimeoutMilliseconds: 5000)]
    private static partial Regex OwnPassage();

    [GeneratedRegex($@"{Remove}[\s\S]*{Data}|{Data}[\s\S]*{Remove}|{Data}-free\b|\bfree\s+of\s[\s\S]*{Data}|\b(saved?|written|copied|exported|shared)\s+without\s[\s\S]*{Data}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Removal();

    [GeneratedRegex(Denial, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DenialWord();
}
