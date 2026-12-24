using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Cli;

/// <summary>A pipeline whose image step holds a value it cannot use: the command names all of them, exits 2 and leaves the file alone.</summary>
public class CliSettingRefusalTests
{
    private readonly ITestOutputHelper _output;

    public CliSettingRefusalTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_value_that_cannot_be_used_is_named_before_anything_is_written(bool dryRun)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        string output = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(output);
        TestFileFactory.CreateTestImage(Path.Combine(input, "photo.jpg"));
        string file = Path.Combine(dir.Path, "refused.ffpipe");
        await PipelineSerializer.SaveAsync(
            PipelineBuilder.New()
                .AddSource("FolderInput", new { path = input })
                .AddTransform("ImageResize", new { width = 50, mode = "exact" })
                .AddTransform("ImageResize", new { width = 50, dpi = 70000 })
                .AddTransform("ImageCompress", new { quality = 80, format = "gif" })
                .AddTransform("ImageConvert", new { format = "bmp" })
                .AddOutput("FolderOutput", new { path = output, mode = "copy" })
                .Build(),
            file);
        byte[] before = await File.ReadAllBytesAsync(file);

        CliRun run = await CliProcess.RunAsync(dryRun ? ["run", file, "--dry-run"] : ["run", file], dir.Path, CancellationToken.None);

        _output.WriteLine($"[cli-refused] dry={dryRun} exit={run.ExitCode}{Environment.NewLine}{run.StdErr}");
        run.ExitCode.Should().Be(2);
        run.StdErr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Should().Equal(
            "Configuration error: Image Resize: 'exact' is not a way to resize. Pick max, min, crop, pad or stretch under Resize Mode ('mode' in the pipeline file).",
            "Image Resize: '70000' is not a resolution it can write. Write a whole number from 0 to 65535 under DPI ('dpi' in the pipeline file); 0 keeps what each picture has.",
            "Image Compress: 'gif' is not a format it can write. Pick jpg, jpeg, png or webp under Output Format ('format' in the pipeline file); without one, each file keeps its format.",
            "Image Convert: 'bmp' is not a format it can write. Pick jpg, jpeg, png, webp or tiff under Target Format ('format' in the pipeline file).");
        Directory.EnumerateFileSystemEntries(output).Should().BeEmpty();
        (await File.ReadAllBytesAsync(file)).Should().Equal(before);
    }
}
