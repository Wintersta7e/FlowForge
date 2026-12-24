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
    private const int MostOnTheWay = 10_000_000;

    // Names under which the library keeps what it read beside the pixels.
    private const string ResolutionUnit = "resolution-unit";
    private const string ExifPreviewField = "jpeg-thumbnail-data";
    private const string XmpField = "xmp-data";
    private const string ProfileField = "icc-profile-data";
    private const string OrientationField = "orientation";
    private const string LibraryLine = "Picture library: {Message}";
    private static readonly string[] PhotoshopFields = ["iptc-data", "photoshop-data"];

    // The order matters: nothing may be opened before the list of allowed formats stands.
    private static readonly EngineStart Start = new(
        () => ModuleInitializer.VipsInitialized, BlockEveryLoader, AllowOwnLoaders, LimitMemoryAndThreads, SendLibraryTextToTheLog);

    // The library keeps no reference of its own to this.
    private static readonly Log.LogDelegate LibraryText = WriteLibraryText;

    private static ILogger? _libraryLog;

    private static readonly AsyncLocal<Action<PictureMoment>?> CurrentWatcher = new();

    private readonly ILogger _logger;

    public ImageEngine(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <summary>
    /// Told what is done with each picture, on the thread that does it. It holds for the code that sets it and the runs
    /// started from there. Only tests set it.
    /// </summary>
    internal static Action<PictureMoment>? Watcher
    {
        get => CurrentWatcher.Value;
        set => CurrentWatcher.Value = value;
    }

    /// <summary>The bytes the library holds at this moment, for the test that nothing stays behind.</summary>
    internal static long LibraryMemory => (long)Stats.Mem;

    /// <summary>Reads a file and says what picture it is. Damage inside the pixels shows only in <see cref="Write"/>.</summary>
    /// <exception cref="ImageRefusedException">The file is no picture the engine changes; the message says why.</exception>
    public async Task<SourcePicture> OpenAsync(string path, CancellationToken ct)
    {
        EnsureStarted();
        Watcher?.Invoke(PictureMoment.Opening);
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
        RefuseSidesTheFormatLacks(output.Format, output.Size?.Width ?? source.Header.Width, output.Size?.Height ?? source.Header.Height);
        if (output.Size is { } size)
        {
            RefuseSizesOutOfReach(size);
            if (size.CutsOff)
            {
                // Damage outside the crop would go unseen.
                ReadWhole(source, ct);
            }
        }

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
                image.SetProgress(new WorkReport(Watcher), ct);
                return image.Avg();
            },
            ct);
    }

    /// <summary>
    /// True when two files show the same: every pixel, the colour profile and which way up. Both are read whole.
    /// </summary>
    /// <exception cref="ImageRefusedException">One of them is damaged.</exception>
    public bool ShowTheSame(SourcePicture one, SourcePicture other, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        ct.ThrowIfCancellationRequested();
        return InLibrary(
            () =>
            {
                using Image first = Load(one.Bytes, one.Header.Format);
                using Image second = Load(other.Bytes, other.Header.Format);
                if ((first.Width, first.Height, first.Bands, first.Format, first.Interpretation)
                    != (second.Width, second.Height, second.Bands, second.Format, second.Interpretation)
                    || Orientation(first) != Orientation(second)
                    || !Profile(first).AsSpan().SequenceEqual(Profile(second)))
                {
                    return false;
                }

                using Image differs = first.NotEqual(second);
                differs.SetProgress(new WorkReport(Watcher), ct);
                return differs.Max() == 0;
            },
            ct);
    }

    private static int Orientation(Image image) =>
        image.Contains(OrientationField) && Convert.ToInt32(image.Get(OrientationField), CultureInfo.InvariantCulture) is >= 2 and <= 8 and int turn ? turn : 1;

    private static byte[] Profile(Image image) => image.Contains(ProfileField) ? (byte[])image.Get(ProfileField) : [];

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
        (double Across, double Down)? resolution = Resolution(image, format, png);
        return new ImageHeader(format, image.Width, image.Height)
        {
            HasTransparency = image.HasAlpha(),
            SixteenBits = image.Format == Enums.BandFormat.Ushort,
            Cmyk = image.Interpretation == Enums.Interpretation.Cmyk,
            StatesDpi = resolution is not null,
            HorizontalDpi = resolution?.Across ?? DefaultDpi,
            VerticalDpi = resolution?.Down ?? DefaultDpi,
            JpegQuality = jpeg?.BrightnessTable is { } table ? JpegQuality.Estimate(table) : null,
            HalvedColours = jpeg?.HalvedColours ?? false,
            Palette = png?.Palette ?? false,
            WorthLosslessWebp = format is ImageFormat.Png or ImageFormat.Gif || (format == ImageFormat.WebP && WebpChunks.IsLossless(bytes)),
        };
    }

    // Null when a file says nothing, or nothing a printer could do. The library still gives a number then.
    private static (double Across, double Down)? Resolution(Image image, ImageFormat format, PngChunks? png)
    {
        if (!image.Contains(ResolutionUnit) && png is not { StatesResolution: true })
        {
            return null;
        }

        // The library reads the EXIF block of a WebP, then sets one pixel per millimetre all the same.
        (double across, double down) = format == ImageFormat.WebP
            ? (DpiInExif(image, "XResolution"), DpiInExif(image, "YResolution"))
            : (image.Xres * MillimetresPerInch, image.Yres * MillimetresPerInch);
        return across is > 0 and <= MaxDpi && down is > 0 and <= MaxDpi ? (across, down) : null;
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
        if (output.Size is { } size)
        {
            Scale(stages, size);
            CutOrAddBars(stages, size);
        }

        PutTransparencyOnWhite(stages, output.Format);
        SetResolution(stages, source.Header, output.Dpi);
        stages.Then(image => image.Mutate(RemovePreviews));

        // With no one to report to, the library would ignore the token.
        stages.Current.SetProgress(new WorkReport(Watcher), ct);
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

    // Calculated in fractions where the library's whole numbers would show: with transparency, and in 16 bits.
    private static void Scale(Stages stages, ResizePlan size)
    {
        (int width, int height) = (size.ScaledWidth, size.ScaledHeight);
        if ((stages.Current.Width, stages.Current.Height) == (width, height))
        {
            return;
        }

        Enums.BandFormat depth = stages.Current.Format;
        if (stages.Current.HasAlpha())
        {
            // Each colour counts as much as its pixel is opaque. Else the colour hidden under transparent pixels,
            // which can be any, would run into their neighbours.
            stages.Then(image => image.Premultiply(maxAlpha: MostOf(depth)));
            Shrink(stages, width, height);
            Enlarge(stages, width, height);
            stages.Then(image => image.Unpremultiply(maxAlpha: MostOf(depth)));
        }
        else
        {
            if (depth == Enums.BandFormat.Ushort)
            {
                stages.Then(image => image.Cast(Enums.BandFormat.Float));
            }

            Shrink(stages, width, height);
            Enlarge(stages, width, height);
        }

        if (stages.Current.Format != depth)
        {
            stages.Then(image => image.Rint());
            stages.Then(image => image.Cast(depth));
        }
    }

    private static void Shrink(Stages stages, int width, int height)
    {
        if (width < stages.Current.Width || height < stages.Current.Height)
        {
            stages.Then(image => image.Resize(
                Math.Min(1, (double)width / image.Width), kernel: Enums.Kernel.Lanczos3, vscale: Math.Min(1, (double)height / image.Height)));
        }
    }

    // The call that shrinks can enlarge too, but it puts the picture half a pixel too far right and down.
    private static void Enlarge(Stages stages, int width, int height)
    {
        if (width > stages.Current.Width || height > stages.Current.Height)
        {
            using var bicubic = Interpolate.NewFromName("bicubic");
            stages.Then(image => image.Affine(
                [(double)width / image.Width, 0, 0, (double)height / image.Height],
                interpolate: bicubic,
                oarea: [0, 0, width, height],
                odx: -0.5,
                ody: -0.5,
                idx: 0.5,
                idy: 0.5,
                premultiplied: true,
                extend: Enums.Extend.Copy));
        }
    }

    // Bars are transparent where the picture can be, else black. For inks that is black alone: no ink at all is white.
    private static void CutOrAddBars(Stages stages, ResizePlan size)
    {
        if (size.CutsOff)
        {
            stages.Then(image => image.ExtractArea(-size.Left, -size.Top, size.Width, size.Height));
        }
        else if (size.HasBars)
        {
            double[] bar = stages.Current.Interpretation == Enums.Interpretation.Cmyk ? [0, 0, 0, MostOf(stages.Current.Format)] : [0];
            stages.Then(image => image.Embed(size.Left, size.Top, size.Width, size.Height, extend: Enums.Extend.Background, background: bar));
        }
    }

    private static double MostOf(Enums.BandFormat depth) => depth == Enums.BandFormat.Ushort ? ushort.MaxValue : byte.MaxValue;

    private static void PutTransparencyOnWhite(Stages stages, ImageFormat target)
    {
        if (target == ImageFormat.Jpeg && stages.Current.HasAlpha())
        {
            double white = MostOf(stages.Current.Format);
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
            filter: KeepsPalette(source, output.Size) ? Enums.ForeignPngFilter.None : Enums.ForeignPngFilter.All,
            keep: Enums.ForeignKeep.All),
        ImageFormat.WebP => image.WebpsaveBuffer(
            q: output.Quality ?? DefaultQuality,
            lossless: output.Quality is null && source.WorthLosslessWebp,
            keep: Enums.ForeignKeep.All),
        ImageFormat.Tiff => image.TiffsaveBuffer(compression: Enums.ForeignTiffCompression.Lzw, keep: Enums.ForeignKeep.All),
        ImageFormat.Gif => image.GifsaveBuffer(keep: Enums.ForeignKeep.All),
        _ => throw new InvalidOperationException($"No encoder for format '{output.Format}'"),
    };

    // Between the few colours of a palette, scaling makes new ones.
    private static bool KeepsPalette(ImageHeader source, ResizePlan? size) =>
        source.Palette && (size is null || (size.ScaledWidth, size.ScaledHeight) == (source.Width, source.Height));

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

    // Far above this many pixels on a side the library gives up, and a crop can get there on the way to a small result.
    private static void RefuseSizesOutOfReach(ResizePlan size)
    {
        if (Math.Max(size.ScaledWidth, size.ScaledHeight) > MostOnTheWay)
        {
            throw new ImageRefusedException($"the picture is too long and narrow to be cropped to {size.Width}x{size.Height}.");
        }

        if ((long)size.Width * size.Height > MaxPixels)
        {
            throw new ImageRefusedException($"this picture would be {size.Width}x{size.Height}; the limit is 268 million pixels.");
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
            Watcher?.Invoke(PictureMoment.LibraryCalled);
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
            Watcher?.Invoke(PictureMoment.Closed);
        }

        // Its pixels come in one pass from first to last row, so a second result needs a second opening.
        internal Image TakeImage()
        {
            Image image = _image ?? throw new InvalidOperationException("This picture was written or disposed before.");
            _image = null;
            return image;
        }
    }

    // The library calls from threads of its own, which know nothing of the watcher.
    private sealed class WorkReport(Action<PictureMoment>? watcher) : IProgress<int>
    {
        public void Report(int value) => watcher?.Invoke(PictureMoment.LibraryAtWork);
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
