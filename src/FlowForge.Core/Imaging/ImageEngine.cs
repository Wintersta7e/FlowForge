using System.Globalization;
using Microsoft.Extensions.Logging;
using NetVips;

namespace FlowForge.Core.Imaging;

/// <summary>
/// Opens and writes pictures. A picture that was not read whole never comes back as a result: the run may delete
/// the original once the new file is delivered. This is the only file that knows the picture library.
/// </summary>
internal sealed class ImageEngine
{
    internal const int MaxSide = 65_535;
    internal const long MaxPixels = 268_435_456;

    private const double MillimetresPerInch = 25.4;
    private const double DefaultDpi = 96;
    private const double MaxDpi = 65_535;
    private const int DefaultQuality = 75;

    // Names under which the library keeps what it read beside the pixels.
    private const string ResolutionUnit = "resolution-unit";
    private const string ExifPreviewField = "jpeg-thumbnail-data";
    private const string XmpField = "xmp-data";
    private const string LibraryLine = "Picture library: {Message}";
    private static readonly string[] PhotoshopFields = ["iptc-data", "photoshop-data"];

    // The order matters: nothing may be opened before the list of allowed formats stands.
    private static readonly EngineStart Start = new(
        () => ModuleInitializer.VipsInitialized, BlockEveryLoader, AllowOwnLoaders, LimitMemoryAndThreads, SendLibraryTextToTheLog);

    // The library keeps no reference of its own to this.
    private static readonly Log.LogDelegate LibraryText = WriteLibraryText;

    private static ILogger? _libraryLog;

    private readonly ILogger _logger;

    public ImageEngine(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <summary>The bytes the library holds at this moment, for the test that nothing stays behind.</summary>
    internal static long LibraryMemory => (long)Stats.Mem;

    /// <summary>Reads a file and says what picture it is. Damage inside the pixels shows only in <see cref="Write"/>.</summary>
    /// <exception cref="ImageRefusedException">The file is no picture the engine changes; the message says why.</exception>
    public async Task<SourcePicture> OpenAsync(string path, CancellationToken ct)
    {
        EnsureStarted();
        if (PreDecodeChecks.WhyTooLarge(path) is { } reason)
        {
            throw new ImageRefusedException(reason);
        }

        byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        ImageFormat format = ImageFormats.Sniff(bytes)
            ?? throw new ImageRefusedException($"this is not a picture FlowForge can open ({ImageFormats.OneOf(ImageFormats.Names)}).");
        ct.ThrowIfCancellationRequested();
        return InLibrary(() => Open(bytes, format), ct);
    }

    /// <summary>The picture as a file of the wanted format. A <see cref="SourcePicture"/> can be written once.</summary>
    /// <exception cref="ImageRefusedException">The source is damaged, or too large for the format.</exception>
    public byte[] Write(SourcePicture source, ImageOutput output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        ct.ThrowIfCancellationRequested();
        RefuseSidesTheFormatLacks(output.Format, source.Header.Width, source.Header.Height);
        return InLibrary(() => WriteOnce(source, output, ct), ct);
    }

    /// <summary>
    /// Reads every pixel and throws them away. For a result that does not need all of the source: a crop, or a file
    /// that is kept as it is.
    /// </summary>
    /// <exception cref="ImageRefusedException">The source is damaged.</exception>
    public void ReadWhole(SourcePicture source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        InLibrary(
            () =>
            {
                // On an image of its own: the pixels of one can be read only once.
                using Image image = Load(source.Bytes, source.Header.Format);
                image.SetProgress(new Progress<int>(), ct);
                return image.Avg();
            },
            ct);
    }

    private static Image Load(byte[] bytes, ImageFormat format) => format switch
    {
        // Broken data in these two is no more than a warning to the library, which then invents the pixels.
        ImageFormat.Jpeg => Image.JpegloadBuffer(bytes, access: Enums.Access.Sequential, failOn: Enums.FailOn.Warning),
        ImageFormat.Gif => Image.GifloadBuffer(bytes, access: Enums.Access.Sequential, failOn: Enums.FailOn.Warning),
        ImageFormat.Png => Image.PngloadBuffer(bytes, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error),
        ImageFormat.WebP => Image.WebploadBuffer(bytes, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error),
        ImageFormat.Tiff => LoadTiff(bytes),
        _ => throw new InvalidOperationException($"No loader for format '{format}'"),
    };

    private static Image LoadTiff(byte[] bytes)
    {
        // The library's own limit of 50 MB for one strip would refuse whole pictures. File size and pixels are limited here.
        return Image.TiffloadBuffer(bytes, unlimited: true, access: Enums.Access.Sequential, failOn: StrictnessFor(TiffTags.Read(bytes)));
    }

    // Uncompressed, LZW and Deflate strips report broken data as errors. For fax, PackBits and JPEG data it is a
    // warning, and in tiles even an error passes below that level. The strict level also refuses a file with a tag
    // the library does not know, so it stays with the kinds that need it.
    private static Enums.FailOn StrictnessFor(TiffTags tags) => tags switch
    {
        { Tiled: true, Compression: 7 } => throw UncheckableTiff(),
        { Tiled: false, Compression: 1 or 5 or 8 or 32946 } => Enums.FailOn.Error,
        { Compression: 1 or 2 or 3 or 4 or 5 or 7 or 8 or 32773 or 32946 } => Enums.FailOn.Warning,
        _ => throw UncheckableTiff(),
    };

    private static SourcePicture Open(byte[] bytes, ImageFormat format)
    {
        Image image = Load(bytes, format);
        try
        {
            PngChunks? png = format == ImageFormat.Png ? PngChunks.Read(bytes) : null;
            RefuseTooManyPixels(image.Width, image.Height);
            RefuseSeveralPictures(png?.Frames ?? (image.Contains("n-pages") ? Convert.ToInt64(image.Get("n-pages"), CultureInfo.InvariantCulture) : 1));
            if (png is { Complete: false } || (format == ImageFormat.Gif && !GifPixels.AreAllThere(bytes)))
            {
                throw Damaged();
            }

            RefuseColoursNoFormatKeeps(image);
            return new SourcePicture(image, bytes, Describe(image, bytes, format, png));
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static ImageHeader Describe(Image image, byte[] bytes, ImageFormat format, PngChunks? png)
    {
        JpegSegments? jpeg = format == ImageFormat.Jpeg ? JpegSegments.Read(bytes) : null;
        (double across, double down) = Resolution(image, format, png);
        return new ImageHeader(format, image.Width, image.Height)
        {
            HasTransparency = image.HasAlpha(),
            SixteenBits = image.Format == Enums.BandFormat.Ushort,
            Cmyk = image.Interpretation == Enums.Interpretation.Cmyk,
            HorizontalDpi = across,
            VerticalDpi = down,
            JpegQuality = jpeg?.BrightnessTable is { } table ? JpegQuality.Estimate(table) : null,
            HalvedColours = jpeg?.HalvedColours ?? false,
            Palette = png?.Palette ?? false,
            WorthLosslessWebp = format is ImageFormat.Png or ImageFormat.Gif || (format == ImageFormat.WebP && WebpChunks.IsLossless(bytes)),
        };
    }

    // When a file says nothing, or nothing a printer could do, the library still gives a number.
    private static (double Across, double Down) Resolution(Image image, ImageFormat format, PngChunks? png)
    {
        if (!image.Contains(ResolutionUnit) && png is not { StatesResolution: true })
        {
            return (DefaultDpi, DefaultDpi);
        }

        // The library reads the EXIF block of a WebP, then sets one pixel per millimetre all the same.
        (double across, double down) = format == ImageFormat.WebP
            ? (DpiInExif(image, "XResolution"), DpiInExif(image, "YResolution"))
            : (image.Xres * MillimetresPerInch, image.Yres * MillimetresPerInch);
        return across is > 0 and <= MaxDpi && down is > 0 and <= MaxDpi ? (across, down) : (DefaultDpi, DefaultDpi);
    }

    // The library gives an EXIF fraction as "300/1 (300, Rational, 1 components, 8 bytes)".
    private static double DpiInExif(Image image, string tag)
    {
        string field = "exif-ifd0-" + tag;
        string[] fraction = image.Contains(field) ? ((string)image.Get(field)).Split(' ')[0].Split('/') : [];
        if (fraction.Length != 2
            || !double.TryParse(fraction[0], NumberStyles.None, CultureInfo.InvariantCulture, out double above)
            || !double.TryParse(fraction[1], NumberStyles.None, CultureInfo.InvariantCulture, out double below))
        {
            return 0;
        }

        bool perCentimetre = string.Equals((string)image.Get(ResolutionUnit), "cm", StringComparison.Ordinal);
        return above / below * (perCentimetre ? MillimetresPerInch / 10 : 1);
    }

    private static byte[] WriteOnce(SourcePicture source, ImageOutput output, CancellationToken ct)
    {
        using var stages = new Stages(source.TakeImage());
        ConvertInksToColours(stages, output.Format);
        PutTransparencyOnWhite(stages, output.Format);
        SetResolution(stages, source.Header, output.Dpi);
        stages.Then(image => image.Mutate(RemovePreviews));

        // With no one to report to, the library would ignore the token.
        stages.Current.SetProgress(new Progress<int>(), ct);
        return Save(stages.Current, source.Header, output);
    }

    // The profile of the inks describes no other colours, so sRGB takes its place. A picture without a valid profile
    // is read with the library's own.
    private static void ConvertInksToColours(Stages stages, ImageFormat target)
    {
        if (stages.Current.Interpretation == Enums.Interpretation.Cmyk && target is not (ImageFormat.Jpeg or ImageFormat.Tiff))
        {
            int depth = stages.Current.Format == Enums.BandFormat.Ushort ? 16 : 8;
            stages.Then(image => image.IccTransform("srgb", embedded: true, inputProfile: "cmyk", depth: depth));
        }
    }

    private static void PutTransparencyOnWhite(Stages stages, ImageFormat target)
    {
        if (target == ImageFormat.Jpeg && stages.Current.HasAlpha())
        {
            double white = stages.Current.Format == Enums.BandFormat.Ushort ? ushort.MaxValue : byte.MaxValue;
            stages.Then(image => image.Flatten(background: [white], maxAlpha: white));
        }
    }

    private static void SetResolution(Stages stages, ImageHeader header, int? dpi)
    {
        double across = (dpi ?? header.HorizontalDpi) / MillimetresPerInch;
        double down = (dpi ?? header.VerticalDpi) / MillimetresPerInch;
        stages.Then(image => image.Copy(xres: across, yres: down));
        if (dpi is not null || !stages.Current.Contains(ResolutionUnit))
        {
            stages.Then(image => image.Mutate(tags => tags.Set(GValue.GStrType, ResolutionUnit, "in")));
        }
    }

    private static void RemovePreviews(MutableImage tags)
    {
        tags.Remove(ExifPreviewField);
        foreach (string field in PhotoshopFields)
        {
            Rewrite(tags, field, EmbeddedPreviews.RemoveFromPhotoshop);
        }

        Rewrite(tags, XmpField, EmbeddedPreviews.RemoveFromXmp);
    }

    private static void Rewrite(MutableImage tags, string field, Func<byte[], byte[]?> change)
    {
        if (!tags.Contains(field))
        {
            return;
        }

        byte[] before = (byte[])tags.Get(field);
        byte[]? after = change(before);
        if (after is null)
        {
            tags.Remove(field);
        }
        else if (after.Length != before.Length)
        {
            tags.Set(GValue.BlobType, field, after);
        }
    }

    private static byte[] Save(Image image, ImageHeader source, ImageOutput output) => output.Format switch
    {
        ImageFormat.Jpeg => image.JpegsaveBuffer(
            q: output.Quality ?? source.JpegQuality ?? DefaultQuality,
            subsampleMode: source.Format == ImageFormat.Jpeg && !source.HalvedColours ? Enums.ForeignSubsample.Off : Enums.ForeignSubsample.On,
            keep: Enums.ForeignKeep.All),
        ImageFormat.Png => image.PngsaveBuffer(
            compression: output.PngLevel,
            filter: source.Palette ? Enums.ForeignPngFilter.None : Enums.ForeignPngFilter.All,
            keep: Enums.ForeignKeep.All),
        ImageFormat.WebP => image.WebpsaveBuffer(
            q: output.Quality ?? DefaultQuality,
            lossless: output.Quality is null && source.WorthLosslessWebp,
            keep: Enums.ForeignKeep.All),
        ImageFormat.Tiff => image.TiffsaveBuffer(compression: Enums.ForeignTiffCompression.Lzw, keep: Enums.ForeignKeep.All),
        ImageFormat.Gif => image.GifsaveBuffer(keep: Enums.ForeignKeep.All),
        _ => throw new InvalidOperationException($"No encoder for format '{output.Format}'"),
    };

    private static void RefuseTooManyPixels(int width, int height)
    {
        if (width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
        {
            throw new ImageRefusedException($"the picture is {width}x{height}; the limit is {MaxSide} on a side and 268 million pixels.");
        }
    }

    private static void RefuseSeveralPictures(long pictures)
    {
        if (pictures > 1)
        {
            throw new ImageRefusedException($"the picture has {pictures} pages or frames; only single pictures can be changed.");
        }
    }

    // Grey, colour or four inks, with at most transparency beside them, in 8 or 16 bits. A TIFF can hold others,
    // which every format written here would bend or cut.
    private static void RefuseColoursNoFormatKeeps(Image image)
    {
        bool kept = (image.Format, image.Interpretation, image.Bands) is
            (Enums.BandFormat.Uchar, Enums.Interpretation.Bw, 1 or 2)
            or (Enums.BandFormat.Uchar, Enums.Interpretation.Srgb, 3 or 4)
            or (Enums.BandFormat.Ushort, Enums.Interpretation.Grey16, 1 or 2)
            or (Enums.BandFormat.Ushort, Enums.Interpretation.Rgb16, 3 or 4)
            or (Enums.BandFormat.Uchar or Enums.BandFormat.Ushort, Enums.Interpretation.Cmyk, 4);
        if (!kept)
        {
            throw new ImageRefusedException("the colours of this TIFF are stored in a way FlowForge cannot keep; save it as PNG first.");
        }
    }

    private static void RefuseSidesTheFormatLacks(ImageFormat format, int width, int height)
    {
        int most = format switch
        {
            ImageFormat.Jpeg => 65_500,
            ImageFormat.WebP => 16_383,
            _ => MaxSide,
        };
        if (width > most || height > most)
        {
            throw new ImageRefusedException($"{ImageFormats.NameOf(format)} allows at most {most} pixels on a side; this picture would be {width}x{height}.");
        }
    }

    private static ImageRefusedException Damaged() => new("the picture is damaged or incomplete.");

    private static ImageRefusedException UncheckableTiff() =>
        new("FlowForge cannot check this kind of TIFF for damage; save it as PNG first.");

    /// <summary>Turns what the library throws into a sentence for the user; its own text goes to the log.</summary>
    private T InLibrary<T>(Func<T> work, CancellationToken ct)
    {
        try
        {
            return work();
        }
        catch (VipsException ex)
        {
            // A stopped save looks like a failed one.
            ct.ThrowIfCancellationRequested();

            // The library collects the errors of all threads in one place, so this text may be about another picture.
            // It is logged as the library's own, and goes with neither the refusal nor a file name.
            _logger.LogInformation(LibraryLine, ex.Message);
            throw Damaged();
        }
    }

    private void EnsureStarted()
    {
        Volatile.Write(ref _libraryLog, _logger);
        if (!Start.Ensure())
        {
            _logger.LogError(ModuleInitializer.Exception, "The picture library did not load");
            throw new ImageRefusedException("the picture library could not be loaded on this system.", ModuleInitializer.Exception);
        }
    }

    // The library would also open SVG, AVIF, CSV and more, whatever the file is called.
    private static void BlockEveryLoader() => Operation.Block("VipsForeignLoad", true);

    private static void AllowOwnLoaders()
    {
        foreach (ImageFormat format in Enum.GetValues<ImageFormat>())
        {
            Operation.Block("VipsForeignLoad" + LoaderClass(format), false);
        }
    }

    private static string LoaderClass(ImageFormat format) => format switch
    {
        ImageFormat.WebP => "Webp",
        ImageFormat.Gif => "Nsgif",
        _ => format.ToString(),
    };

    // More threads than four were measured to cost memory and gain no time.
    private static void LimitMemoryAndThreads()
    {
        Cache.Max = 0;
        NetVips.NetVips.Concurrency = Math.Min(4, Environment.ProcessorCount);
    }

    // Without a handler the library writes to the error output of the command. Its warnings are no more than
    // information here: the command shows warnings, and the refusal already says what matters.
    private static void SendLibraryTextToTheLog() => Log.SetLogHandler("VIPS", Enums.LogLevelFlags.All, LibraryText);

    private static void WriteLibraryText(string domain, Enums.LogLevelFlags level, string message)
    {
        const Enums.LogLevelFlags serious = Enums.LogLevelFlags.Error | Enums.LogLevelFlags.Critical | Enums.LogLevelFlags.Warning;
        Volatile.Read(ref _libraryLog)?.Log(
            (level & serious) != default ? LogLevel.Information : LogLevel.Debug, LibraryLine, message);
    }

    /// <summary>An opened picture. It holds memory outside the runtime, so whoever opened it disposes it.</summary>
    internal sealed class SourcePicture : IDisposable
    {
        private Image? _image;

        internal SourcePicture(Image image, byte[] bytes, ImageHeader header)
        {
            _image = image;
            Bytes = bytes;
            Header = header;
        }

        public ImageHeader Header { get; }

        /// <summary>The file as it was read.</summary>
        internal byte[] Bytes { get; }

        public void Dispose()
        {
            _image?.Dispose();
            _image = null;
        }

        // Its pixels come in one pass from first to last row, so a second result needs a second opening.
        internal Image TakeImage()
        {
            Image image = _image ?? throw new InvalidOperationException("This picture was written or disposed before.");
            _image = null;
            return image;
        }
    }

    /// <summary>The images a result is built from, one out of the other; all are disposed together.</summary>
    private sealed class Stages : IDisposable
    {
        private readonly Stack<Image> _images = new();

        internal Stages(Image first) => _images.Push(first);

        internal Image Current => _images.Peek();

        public void Dispose()
        {
            while (_images.TryPop(out Image? image))
            {
                image.Dispose();
            }
        }

        internal void Then(Func<Image, Image> step) => _images.Push(step(Current));
    }
}
