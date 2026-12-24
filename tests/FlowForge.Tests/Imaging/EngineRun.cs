using FlowForge.Core.Imaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Imaging;

/// <summary>Runs the image engine on one file.</summary>
internal static class EngineRun
{
    internal static async Task<ImageHeader> OpenAsync(string path)
    {
        using ImageEngine.SourcePicture source = await new ImageEngine(NullLogger.Instance).OpenAsync(path, CancellationToken.None);
        return source.Header;
    }

    /// <summary>Writes the picture beside the other files of a test and returns the path of the result.</summary>
    internal static Task<string> WriteAsync(string path, ImageOutput output, string folder, ILogger? logger = null) =>
        WriteAsync(path, _ => output, folder, logger);

    /// <summary>The same in another size.</summary>
    internal static Task<string> ResizeAsync(string path, ImageFormat format, int? width, int? height, ResizeMode mode, string folder) => WriteAsync(
        path,
        picture => new ImageOutput(format) { Size = ResizeGeometry.Plan(picture.Width, picture.Height, width, height, mode, keepAspect: true) },
        folder);

    private static async Task<string> WriteAsync(string path, Func<ImageHeader, ImageOutput> choose, string folder, ILogger? logger = null)
    {
        var engine = new ImageEngine(logger ?? NullLogger.Instance);
        using ImageEngine.SourcePicture source = await engine.OpenAsync(path, CancellationToken.None);
        ImageOutput output = choose(source.Header);
        byte[] picture = engine.Write(source, output, CancellationToken.None);
        string written = Path.Combine(folder, Guid.NewGuid().ToString("N") + ImageFormats.ExtensionOf(output.Format));
        await File.WriteAllBytesAsync(written, picture);
        return written;
    }

    /// <summary>The sentence a file is refused with, on opening or on writing it as PNG; null when it is not.</summary>
    internal static async Task<string?> RefusalAsync(byte[] file, string folder, string name = "picture.jpg")
    {
        string path = Path.Combine(folder, name);
        await File.WriteAllBytesAsync(path, file);
        try
        {
            await WriteAsync(path, new ImageOutput(ImageFormat.Png), folder);
            return null;
        }
        catch (ImageRefusedException ex)
        {
            return ex.Message;
        }
    }
}
