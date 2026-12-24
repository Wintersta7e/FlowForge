using FlowForge.Core.Imaging;
using FluentAssertions;

namespace FlowForge.Tests.Imaging;

public class ResizeGeometryTests
{
    [Theory]
    [InlineData("Max", 1000, 750, 333, null, 333, 250)]
    [InlineData("Max", 1000, 750, null, 333, 444, 333)]
    [InlineData("Max", 640, 480, 401, 401, 401, 301)]
    [InlineData("Max", 642, 300, null, 75, 160, 75)]
    [InlineData("Max", 3, 1000, 1, null, 1, 333)]
    [InlineData("Max", 1000, 3, 100, 100, 100, 1)]
    [InlineData("Max", 300, 200, 1000, 1000, 300, 200)]
    [InlineData("Max", 300, 200, 1000, 100, 150, 100)]
    [InlineData("Min", 640, 480, 401, 401, 535, 401)]
    [InlineData("Min", 262, 69, 235, 50, 235, 62)]
    [InlineData("Min", 300, 200, 1000, 1000, 300, 200)]
    [InlineData("Min", 300, 200, 400, 100, 300, 200)]
    [InlineData("Min", 300, 200, null, 100, 150, 100)]
    [InlineData("Min", 300, 200, 1000, null, 300, 200)]
    [InlineData("Crop", 300, 200, 600, null, 600, 400)]
    [InlineData("Pad", 300, 200, 600, null, 600, 400)]
    [InlineData("Stretch", 300, 200, null, 400, 600, 400)]
    [InlineData("Stretch", 1000, 750, 200, 400, 200, 400)]
    [InlineData("Stretch", 3, 1000, 1, null, 1, 333)]
    public void A_picture_without_bars_or_a_cut_is_only_scaled(string mode, int width, int height, int? boxWidth, int? boxHeight, int newWidth, int newHeight) =>
        ResizeGeometry.Plan(width, height, boxWidth, boxHeight, Enum.Parse<ResizeMode>(mode), keepAspect: true)
            .Should().Be(new ResizePlan(newWidth, newHeight, 0, 0, newWidth, newHeight));

    [Theory]
    [InlineData("Crop", 300, 200, 1000, 1000, 1500, 1000, -250, 0)]
    [InlineData("Crop", 200, 300, 100, 100, 100, 150, 0, -25)]
    [InlineData("Crop", 101, 50, 50, 50, 101, 50, -26, 0)]
    [InlineData("Crop", 400, 200, 100, 50, 100, 50, 0, 0)]
    [InlineData("Pad", 640, 480, 401, 400, 401, 301, 0, 50)]
    [InlineData("Pad", 300, 200, 1000, 1000, 1000, 667, 0, 167)]
    [InlineData("Pad", 200, 300, 100, 50, 33, 50, 34, 0)]
    public void A_crop_and_a_pad_lie_in_the_middle(string mode, int width, int height, int boxWidth, int boxHeight, int scaledWidth, int scaledHeight, int left, int top) =>
        ResizeGeometry.Plan(width, height, boxWidth, boxHeight, Enum.Parse<ResizeMode>(mode), keepAspect: true)
            .Should().Be(new ResizePlan(scaledWidth, scaledHeight, left, top, boxWidth, boxHeight));

    [Theory]
    [InlineData("Max")]
    [InlineData("Min")]
    [InlineData("Crop")]
    [InlineData("Pad")]
    [InlineData("Stretch")]
    public void Without_the_shape_every_mode_stretches(string mode) =>
        ResizeGeometry.Plan(300, 200, 1000, 50, Enum.Parse<ResizeMode>(mode), keepAspect: false).Should().Be(new ResizePlan(1000, 50, 0, 0, 1000, 50));

    [Fact]
    public void Any_size_keeps_the_promise_of_its_mode()
    {
        var random = new Random(5);
        for (int i = 0; i < 20_000; i++)
        {
            (int width, int height, int across, int down) = (Side(), Side(), Side(), Side());
            string what = $"{width}x{height} into {across}x{down}";

            ResizePlan max = ResizeGeometry.Plan(width, height, across, down, ResizeMode.Max, keepAspect: true);
            (max.Width <= Math.Min(width, across) && max.Height <= Math.Min(height, down)).Should().BeTrue(what);
            (max.Width == across || max.Height == down || (max.Width, max.Height) == (width, height)).Should().BeTrue(what);

            ResizePlan min = ResizeGeometry.Plan(width, height, across, down, ResizeMode.Min, keepAspect: true);
            (min.Width >= Math.Min(width, across) && min.Height >= Math.Min(height, down)).Should().BeTrue(what);
            (min.Width == across || min.Height == down || (min.Width, min.Height) == (width, height)).Should().BeTrue(what);

            ResizePlan crop = ResizeGeometry.Plan(width, height, across, down, ResizeMode.Crop, keepAspect: true);
            (crop.HasBars, crop.Width, crop.Height).Should().Be((false, across, down), what);
            (crop.Left <= 0 && crop.Top <= 0 && crop.Left + crop.ScaledWidth >= across && crop.Top + crop.ScaledHeight >= down).Should().BeTrue(what);

            ResizePlan pad = ResizeGeometry.Plan(width, height, across, down, ResizeMode.Pad, keepAspect: true);
            (pad.CutsOff, pad.Width, pad.Height).Should().Be((false, across, down), what);
            (pad.Left >= 0 && pad.Top >= 0 && pad.Left + pad.ScaledWidth <= across && pad.Top + pad.ScaledHeight <= down).Should().BeTrue(what);
        }

        // Small and large sides alike.
        int Side() => (int)Math.Pow(2, random.NextDouble() * 15);
    }
}
