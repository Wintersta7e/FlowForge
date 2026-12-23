using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using Xunit.Abstractions;

namespace FlowForge.Tests.Docs;

/// <summary>
/// No step is there to remove metadata, so a photo's position goes wherever its copies go. A document that
/// says FlowForge removes it could make someone publish where they live. Saying that it does not is welcome.
/// </summary>
public partial class MetadataClaimTests
{
    private const string Data = @"\b(meta-?data|exif|gps|geo-?tags?|location\s+(data|information)|camera\s+(data|details))\b";

    private const string Remove = @"\b(strip|remov|delet|eras|clear|wip|scrub|discard|clean|anonymi[sz])(s|es|e|ed|ped|ping|ing|al|ion)?\b";

    private const string Denial = @"\b(no|not|never|nothing|none|neither|nor|cannot)\b|n['’]t\b";

    private static readonly string[] Documents = ["README.md", "docs/USER_GUIDE.md", "samples/README.md"];

    private readonly ITestOutputHelper _output;

    public MetadataClaimTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Docs_never_say_metadata_is_removed()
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
                mismatches.Add($"{document}:{line}: says '{claim.Value.Trim()}', but no step does that");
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
    public void A_claim_of_removal_is_found(string text) => RemovalClaims(text).Should().NotBeEmpty();

    [Theory]
    [InlineData("FlowForge does not remove metadata.")]
    [InlineData("No step strips EXIF or location data.")]
    [InlineData("It removes no metadata.")]
    [InlineData("Metadata is not removed, and neither is the GPS position.")]
    [InlineData("The copies are not free of metadata.")]
    [InlineData("All three versions keep the photo's metadata, including its GPS position.")]
    [InlineData("Metadata Extract reads EXIF data. A move removes the original.")]
    public void A_denial_or_another_subject_passes(string text) => RemovalClaims(text).Should().BeEmpty();

    // The owner of the claim: the steps that write a new picture file. TIFF and BMP lose the position as a
    // side effect of the format; that is no way to clean a photo, since TIFF still names the camera and the date.
    [Theory]
    [InlineData("ImageResize", "", true)]
    [InlineData("ImageCompress", "", true)]
    [InlineData("ImageConvert", "jpg", true)]
    [InlineData("ImageConvert", "png", true)]
    [InlineData("ImageConvert", "webp", true)]
    [InlineData("ImageConvert", "tiff", false)]
    [InlineData("ImageConvert", "bmp", false)]
    public async Task Image_steps_keep_the_position_of_a_photo(string typeKey, string format, bool kept)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        using (var image = new Image<Rgb24>(40, 30))
        {
            image.Metadata.ExifProfile = new ExifProfile();
            image.Metadata.ExifProfile.SetValue(ExifTag.GPSLatitudeRef, "N");
            await image.SaveAsJpegAsync(Path.Combine(input, "photo.jpg"));
        }

        object config = typeKey switch
        {
            "ImageResize" => new { width = 20 },
            "ImageCompress" => new { quality = 80 },
            _ => new { format },
        };
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, filter = "*.jpg" })
            .AddTransform(typeKey, config)
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "copy" })
            .Build();
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);
        await runner.RunAsync(graph);

        using Image copy = await Image.LoadAsync(Directory.GetFiles(dir.OutputPath).Single());
        IExifValue<string>? position = null;
        copy.Metadata.ExifProfile?.TryGetValue(ExifTag.GPSLatitudeRef, out position);
        (position?.Value).Should().Be(kept ? "N" : null);
    }

    // Judged clause by clause: "never changes the input" must not excuse "removes EXIF data" beside it.
    private static List<Match> RemovalClaims(string text) =>
        Clause().Matches(text).Where(clause => Removal().IsMatch(clause.Value) && !DenialWord().IsMatch(clause.Value)).ToList();

    [GeneratedRegex(@"(?:(?!\band\b|\bbut\b|\r?\n\s*\r?\n|\r?\n\s*[-*#|]|[.,;:!?|])[\s\S])+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Clause();

    [GeneratedRegex($@"{Remove}[\s\S]*{Data}|{Data}[\s\S]*{Remove}|{Data}-free\b|\bfree\s+of\s[\s\S]*{Data}|\b(saved?|written|copied|exported|shared)\s+without\s[\s\S]*{Data}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Removal();

    [GeneratedRegex(Denial, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DenialWord();
}
