using FlowForge.Core.Imaging;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using NetVips;
using Xunit.Abstractions;

namespace FlowForge.Tests.Imaging;

public class EngineStartTests
{
    private readonly ITestOutputHelper _output;

    public EngineStartTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Threads_that_arrive_together_find_every_step_done_once_and_in_order()
    {
        var done = new List<string>();
        using var arrived = new Barrier(8);
        var start = new EngineStart(
            () =>
            {
                Thread.Yield();
                done.Add("loaded");
                return true;
            },
            () => done.Add("block"),
            () => done.Add("allow"),
            () => done.Add("limits"));

        string[] seen = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(
            () =>
            {
                arrived.SignalAndWait();
                return $"{start.Ensure()} {string.Join(' ', done)}";
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        seen.Should().AllBe("True loaded block allow limits");
    }

    [Fact]
    public void A_library_that_did_not_load_is_asked_for_nothing()
    {
        int steps = 0;
        var start = new EngineStart(() => false, () => steps++);

        start.Ensure().Should().BeFalse();
        start.Ensure().Should().BeFalse();
        steps.Should().Be(0);
    }

    [Fact]
    public void A_step_that_fails_leaves_the_library_closed_until_all_have_run()
    {
        int allowed = 0;
        bool broken = true;
        var start = new EngineStart(() => true, () => { if (broken) { throw new InvalidOperationException("no"); } }, () => allowed++);

        FluentActions.Invoking(start.Ensure).Should().Throw<InvalidOperationException>();
        allowed.Should().Be(0);
        broken = false;
        start.Ensure().Should().BeTrue();
        allowed.Should().Be(1);
    }

    // The one place where a test calls the library itself: a list of allowed formats without effect shows nowhere else.
    [Fact]
    public async Task Loaders_of_other_formats_are_closed_in_the_library()
    {
        using var dir = new TempDirectory();
        await EngineRun.OpenAsync(TestFileFactory.ImageFixturePath("palette.png"));

        // Every loader the library has, by its own list, so one that a new version brings is seen as well.
        string[] loaders = [.. NetVips.NetVips.GetOperations().Where(name => name.Contains("load", StringComparison.Ordinal) && name is not "profile_load")];
        string[] open = [.. loaders.Where(name => !FlagsOf(name).HasFlag(Enums.OperationFlags.BLOCKED))];

        _output.WriteLine($"[loaders] {loaders.Length}: {string.Join(' ', loaders)}");
        loaders.Should().Contain(["svgload_buffer", "heifload_buffer", "uhdrload_buffer", "csvload", "matrixload", "rawload", "vipsload"]);
        open.Select(name => name.Split('_')[0]).Distinct(StringComparer.Ordinal).Should().BeEquivalentTo("jpegload", "pngload", "webpload", "tiffload", "gifload");

        // The mark does what it says: each of these files is whole and opens in the library as it comes.
        using Image drawing = Image.Black(9, 9).Copy(interpretation: Enums.Interpretation.Srgb);
        byte[] avif = drawing.HeifsaveBuffer(compression: Enums.ForeignHeifCompression.Av1);
        string numbers = Path.Combine(dir.Path, "numbers.csv");
        await File.WriteAllTextAsync(numbers, "1,2,3");
        string own = Path.Combine(dir.Path, "own.v");
        drawing.Vipssave(own);
        foreach (Func<Image> load in new Func<Image>[]
        {
            () => Image.SvgloadBuffer("<svg xmlns='http://www.w3.org/2000/svg' width='9' height='9'/>"u8.ToArray()),
            () => Image.HeifloadBuffer(avif),
            () => Image.Csvload(numbers),
            () => Image.Rawload(numbers, 1, 1, 1),
            () => Image.Vipsload(own),
            () => Image.NewFromBuffer(avif),
        })
        {
            load.Should().Throw<VipsException>();
        }
    }

    private static Enums.OperationFlags FlagsOf(string name)
    {
        using var operation = Operation.NewFromName(name);
        return operation.GetFlags();
    }
}
