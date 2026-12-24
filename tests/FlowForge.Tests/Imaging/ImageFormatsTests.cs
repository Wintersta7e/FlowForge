using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Imaging;

public partial class ImageFormatsTests
{
    private const string Name = "jpe?g|jfif|png|webp|tiff?|gif|bmp|dib|hei[cf]|avif";

    private readonly ITestOutputHelper _output;

    public ImageFormatsTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void The_table_says_which_step_writes_what()
    {
        ImageFormats.ConvertTargets.Should().Equal("jpg", "jpeg", "png", "webp", "tiff");
        ImageFormats.CompressTargets.Should().Equal("jpg", "jpeg", "png", "webp");
        ImageFormats.CompressExtensions.Should().Equal("jpg", "jpeg", "jfif", "png", "webp");
        ImageFormats.ResizeExtensions.Should().Equal("jpg", "jpeg", "jfif", "png", "webp", "tif", "tiff", "gif");

        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.GetConfigSchema("ImageConvert").Single(field => field.Options is not null).Options.Should().Equal(ImageFormats.ConvertTargets);
        registry.GetConfigSchema("ImageCompress").Single(field => field.Options is not null).Options.Should().Equal(ImageFormats.CompressTargets);
    }

    [Theory]
    [InlineData(".jpg", "Jpeg", ".jpg")]
    [InlineData("JPEG", "Jpeg", ".jpg")]
    [InlineData(".jfif", "Jpeg", ".jpg")]
    [InlineData(".Png", "Png", ".png")]
    [InlineData(".webp", "WebP", ".webp")]
    [InlineData(".tif", "Tiff", ".tiff")]
    [InlineData(".gif", "Gif", ".gif")]
    [InlineData(".bmp", null, null)]
    [InlineData(".jpe", null, null)]
    [InlineData("", null, null)]
    public void A_name_tells_the_format_in_any_letter_case(string extension, string? format, string? written)
    {
        ImageFormat? found = ImageFormats.ByExtension(extension);

        found?.ToString().Should().Be(format);
        (found is { } known ? ImageFormats.ExtensionOf(known) : null).Should().Be(written);
        ImageFormats.ResizeTarget(extension).Should().Be(found);
    }

    [Theory]
    [InlineData("photo-tagged.jpg", "Jpeg")]
    [InlineData("cmyk.jpg", "Jpeg")]
    [InlineData("palette.png", "Png")]
    [InlineData("lossless.webp", "WebP")]
    [InlineData("photo-tagged.tiff", "Tiff")]
    [InlineData("bigtiff.tiff", "Tiff")]
    [InlineData("photo.gif", "Gif")]
    public void The_first_bytes_tell_the_format_and_a_shorter_start_does_not(string fixture, string expected)
    {
        byte[] content = File.ReadAllBytes(TestFileFactory.ImageFixturePath(fixture));

        ImageFormats.Sniff(content)?.ToString().Should().Be(expected);
        ImageFormats.Sniff(content.AsSpan(0, 2)).Should().BeNull();
    }

    [Fact]
    public void Every_signature_is_known_and_other_files_are_not()
    {
        ImageFormats.Sniff("GIF87a"u8).Should().Be(ImageFormat.Gif);
        ImageFormats.Sniff([0x4D, 0x4D, 0x00, 0x2A]).Should().Be(ImageFormat.Tiff);
        ImageFormats.Sniff([0x4D, 0x4D, 0x00, 0x2B]).Should().Be(ImageFormat.Tiff);
        ImageFormats.Sniff("RIFF\0\0\0\0WAVEfmt "u8).Should().BeNull("a sound file starts like a WebP");
        ImageFormats.Sniff("BM\0\0\0\0\0\0"u8).Should().BeNull();
        ImageFormats.Sniff("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8).Should().BeNull();
        ImageFormats.Sniff([]).Should().BeNull();
    }

    // Two format names side by side in code are a second list, which stays behind when the table changes. File
    // patterns such as "*.jpg;*.png" are answers a user may change, and comments are prose.
    [Fact]
    public void No_other_source_file_lists_formats()
    {
        string root = RepoRoot.Combine("src");
        char separator = Path.DirectorySeparatorChar;
        string[] files = Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".axaml")
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .ToArray();

        var found = files
            .SelectMany(file => FormatList().Matches(WithoutComments(File.ReadAllText(file))).Select(match => $"{Path.GetRelativePath(root, file)}: {match.Value}"))
            .ToList();

        _output.WriteLine($"[formats] scanned={files.Length} lists={found.Count}{Environment.NewLine}{string.Join(Environment.NewLine, found)}");
        files.Length.Should().BeGreaterThan(100);
        found.Should().OnlyContain(line => line.StartsWith(Path.Combine("FlowForge.Core", "Imaging", "ImageFormats.cs"), StringComparison.Ordinal))
            .And.NotBeEmpty("the check must see the one list there is");
    }

    private static string WithoutComments(string source) =>
        string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    // Quoted names with little between them, or names in a sentence with a comma or a dot between them.
    [GeneratedRegex(
        $"""
        "\.?({Name})"[^";]{"{1,40}"}"\.?({Name})"|\b({Name})(,\s|\s·\s)({Name})\b
        """,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex FormatList();
}
