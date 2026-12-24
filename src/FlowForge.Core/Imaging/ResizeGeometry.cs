namespace FlowForge.Core.Imaging;

/// <summary>The arithmetic of a resize. It knows sizes only, no pixels.</summary>
internal static class ResizeGeometry
{
    /// <summary>
    /// Plans a new size. With one side of the box left out, the shape is kept in every mode; without
    /// <paramref name="keepAspect"/>, every mode stretches. No side becomes smaller than one pixel.
    /// </summary>
    internal static ResizePlan Plan(int width, int height, int? boxWidth, int? boxHeight, ResizeMode mode, bool keepAspect)
    {
        bool mayEnlarge = !keepAspect || mode is not (ResizeMode.Max or ResizeMode.Min);
        if (boxWidth is not { } across || boxHeight is not { } down)
        {
            (int To, int From) only = boxWidth is { } one ? (one, width) : (boxHeight ?? height, height);
            return Whole(Scale(width, height, only, mayEnlarge));
        }

        if (!keepAspect || mode is ResizeMode.Stretch)
        {
            return Whole((across, down));
        }

        // The side that needs the smaller factor decides when all of the picture must fit, the other one when it must cover.
        bool widthIsTighter = (long)across * height < (long)down * width;
        bool fits = mode is ResizeMode.Max or ResizeMode.Pad;
        (int Width, int Height) scaled = Scale(width, height, widthIsTighter == fits ? (across, width) : (down, height), mayEnlarge);
        return mode is ResizeMode.Crop or ResizeMode.Pad
            ? new ResizePlan(scaled.Width, scaled.Height, Middle(across - scaled.Width), Middle(down - scaled.Height), across, down)
            : Whole(scaled);
    }

    private static ResizePlan Whole((int Width, int Height) scaled) => new(scaled.Width, scaled.Height, 0, 0, scaled.Width, scaled.Height);

    private static (int Width, int Height) Scale(int width, int height, (int To, int From) factor, bool mayEnlarge) =>
        factor.To >= factor.From && !mayEnlarge ? (width, height) : (Scale(width, factor), Scale(height, factor));

    // Multiplied before it is divided, so a half is a half and rounds to the even number.
    private static int Scale(int side, (int To, int From) factor) => Math.Max(1, (int)Math.Round((double)((long)side * factor.To) / factor.From));

    // An odd pixel goes to the left and upper bar, or is cut off there.
    private static int Middle(int space) => space - (space / 2);
}
