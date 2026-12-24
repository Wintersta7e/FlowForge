using FlowForge.Core.Imaging;
using FlowForge.Tests.Helpers;
using FluentAssertions;

namespace FlowForge.Tests.Imaging;

public class JpegQualityTests
{
    [Fact]
    public void Quality_of_every_standard_table_is_found()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "photo.jpg");
        var wrong = new List<string>();
        for (int quality = 1; quality <= 100; quality++)
        {
            TestFileFactory.CreatePhoto(path, 16, 16, seed: 1, quality);
            int estimate = JpegQuality.Estimate(JpegSegments.Read(File.ReadAllBytes(path)).BrightnessTable!);
            if (Math.Abs(estimate - quality) > 1)
            {
                wrong.Add($"{quality} read as {estimate}");
            }
        }

        wrong.Should().BeEmpty();
    }

    [Fact]
    public void Cut_off_segments_end_the_search()
    {
        byte[] file = DamagedPictures.Fixture("photo-tagged.jpg");
        foreach (int length in Enumerable.Range(0, 700))
        {
            JpegSegments.Read(file.AsSpan(0, length)).BrightnessTable?.Length.Should().Be(64);
        }
    }
}
