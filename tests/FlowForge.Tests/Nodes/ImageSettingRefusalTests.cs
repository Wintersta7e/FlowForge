using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>A setting an image step cannot use is refused before the run, by name and with what is allowed; it is never taken for another.</summary>
public class ImageSettingRefusalTests
{
    private const string ConvertChoices = " is not a format it can write. Pick jpg, jpeg, png, webp or tiff under Target Format ('format' in the pipeline file).";
    private const string CompressChoices = " is not a format it can write. Pick jpg, jpeg, png or webp under Output Format ('format' in the pipeline file); without one, each file keeps its format.";
    private const string ModeChoices = " is not a way to resize. Pick max, min, crop, pad or stretch under Resize Mode ('mode' in the pipeline file).";
    private const string DpiChoices = " is not a resolution it can write. Write a whole number from 0 to 65535 under DPI ('dpi' in the pipeline file); 0 keeps what each picture has.";

    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);

    [Theory]
    [InlineData("ImageConvert", """{"format":"bmp"}""", "Image Convert: 'bmp'" + ConvertChoices)]
    [InlineData("ImageConvert", """{"format":"BMP"}""", "Image Convert: 'BMP'" + ConvertChoices)]
    [InlineData("ImageConvert", """{"format":"gif"}""", "Image Convert: 'gif'" + ConvertChoices)]
    [InlineData("ImageConvert", """{"format":"jfif"}""", "Image Convert: 'jfif'" + ConvertChoices)]
    [InlineData("ImageConvert", """{"format":7}""", "Image Convert: '7'" + ConvertChoices)]
    [InlineData("ImageCompress", """{"quality":80,"format":"bmp"}""", "Image Compress: 'bmp'" + CompressChoices)]
    [InlineData("ImageCompress", """{"quality":80,"format":"tiff"}""", "Image Compress: 'tiff'" + CompressChoices)]
    [InlineData("ImageCompress", """{"quality":80,"format":7}""", "Image Compress: '7'" + CompressChoices)]
    [InlineData("ImageResize", """{"width":50,"mode":"exact"}""", "Image Resize: 'exact'" + ModeChoices)]
    [InlineData("ImageResize", """{"width":50,"mode":"exact","maintainAspect":false}""", "Image Resize: 'exact'" + ModeChoices)]
    [InlineData("ImageResize", """{"width":50,"mode":5}""", "Image Resize: '5'" + ModeChoices)]
    [InlineData("ImageResize", """{"width":50,"dpi":-1}""", "Image Resize: '-1'" + DpiChoices)]
    [InlineData("ImageResize", """{"width":50,"dpi":65536}""", "Image Resize: '65536'" + DpiChoices)]
    [InlineData("ImageResize", """{"width":50,"dpi":99999999999}""", "Image Resize: '99999999999'" + DpiChoices)]
    [InlineData("ImageResize", """{"width":50,"dpi":72.5}""", "Image Resize: '72.5'" + DpiChoices)]
    [InlineData("ImageResize", """{"width":50,"dpi":"300"}""", "Image Resize: '300'" + DpiChoices)]
    public void A_value_that_cannot_be_used_is_named_with_what_is_allowed(string typeKey, string settings, string expected) =>
        Refusals(typeKey, settings).Should().Equal(expected);

    [Theory]
    [InlineData("ImageConvert", """{"format":"JPEG"}""")]
    [InlineData("ImageConvert", """{"format":"Tiff"}""")]
    [InlineData("ImageCompress", """{"quality":80,"format":"WebP"}""")]
    [InlineData("ImageCompress", """{"quality":80,"format":null}""")]
    [InlineData("ImageCompress", """{"quality":80,"format":""}""")]
    [InlineData("ImageResize", """{"width":50,"mode":"STRETCH"}""")]
    [InlineData("ImageResize", """{"width":50,"mode":"min"}""")]
    [InlineData("ImageResize", """{"width":50,"mode":null,"dpi":null}""")]
    [InlineData("ImageResize", """{"width":50,"mode":""}""")]
    [InlineData("ImageResize", """{"width":50,"dpi":0}""")]
    [InlineData("ImageResize", """{"width":50,"dpi":65535}""")]
    public void A_value_on_the_list_or_none_at_all_is_taken_whatever_its_letter_case(string typeKey, string settings) =>
        Refusals(typeKey, settings).Should().BeEmpty();

    [Theory]
    [InlineData("ImageConvert", "format")]
    [InlineData("ImageCompress", "format")]
    [InlineData("ImageResize", "mode")]
    public void Every_choice_the_app_offers_is_taken(string typeKey, string key)
    {
        IReadOnlyList<string> options = Registry.GetConfigSchema(typeKey).Single(field => string.Equals(field.Key, key, StringComparison.Ordinal)).Options!;

        options.Should().NotBeEmpty();
        options.SelectMany(option => Refusals(typeKey, $$"""{"width":50,"quality":80,"{{key}}":"{{option}}"}""")).Should().BeEmpty();
    }

    [Fact]
    public async Task Dpi_of_zero_keeps_the_resolution_of_the_picture()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreateTestImage(source);
        TestFileFactory.SetResolution(source, unit: 1, density: 240);
        var node = (ITransformNode)Registry.CreateInstance(PipelineBuilder.Node("ImageResize", new { width = 50, dpi = 0 }));

        string written = (await node.TransformAsync(new() { OriginalPath = source, CurrentPath = source, ContentPath = source }, ctx)).Single().ContentPath;

        written.Should().NotBe(source);
        PictureReader.DotsPerInch(written).Should().Be((240, 240));
    }

    private static IEnumerable<string> Refusals(string typeKey, string settings)
    {
        var node = new NodeDefinition { TypeKey = typeKey, Config = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings)! };
        return NodeConfigCheck.Check(new PipelineGraph { Nodes = { node } }, Registry).Select(issue => issue.Message);
    }
}
