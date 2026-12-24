using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>The dates of a file are those of its original, whatever a step wrote since; its size is that of what it is now.</summary>
public class OriginalDateTests
{
    private static readonly DateTime Early = new(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private static readonly DateTime Late = new(2021, 8, 9, 10, 11, 12, DateTimeKind.Utc);

    public static TheoryData<string, object> ImageSteps() => new()
    {
        { "ImageConvert", new { format = "png" } },
        { "ImageCompress", new { quality = 50 } },
        { "ImageResize", new { width = 20 } },
    };

    [Theory]
    [MemberData(nameof(ImageSteps))]
    public async Task Delivered_picture_has_the_date_of_its_original(string typeKey, object config)
    {
        using var dir = new TempDirectory();
        Photo(dir, "a.jpg", Early);

        ExecutionResult result = await RunAsync(dir, (typeKey, config), ("ImageResize", new { width = 10 }));

        FileJob job = result.Jobs.Should().ContainSingle().Subject;
        job.Status.Should().Be(FileJobStatus.Succeeded, job.ErrorMessage);
        job.ContentPath.Should().NotBe(job.OriginalPath, "the step must have written a picture");
        File.GetLastWriteTimeUtc(job.CurrentPath).Should().Be(Early);
    }

    [Fact]
    public async Task Picture_changed_in_its_own_folder_keeps_its_date()
    {
        using var dir = new TempDirectory();
        string photo = Photo(dir, "a.jpg", Early);
        long size = new FileInfo(photo).Length;
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Input(dir) })
            .AddTransform("ImageResize", new { width = 20 })
            .AddOutput("FolderOutput", new { path = Input(dir), overwrite = true })
            .Build();

        (await Runner(dir).RunAsync(graph)).Succeeded.Should().Be(1);

        new FileInfo(photo).Length.Should().NotBe(size);
        File.GetLastWriteTimeUtc(photo).Should().Be(Early);
    }

    // The later file is found first and staged first, so a date of the run would leave the order as it is.
    [Theory]
    [InlineData("modifiedAt")]
    [InlineData("createdAt")]
    public async Task Sort_by_date_after_an_image_step_goes_by_the_originals(string field)
    {
        using var dir = new TempDirectory();
        string late = Photo(dir, "a.jpg", Late);
        string early = Photo(dir, "b.jpg", Early);
        if (OperatingSystem.IsWindows())
        {
            File.SetCreationTimeUtc(late, Late);
            File.SetCreationTimeUtc(early, Early);
        }

        File.GetCreationTimeUtc(early).Should().BeBefore(File.GetCreationTimeUtc(late), "the test needs two dates");
        (string, object)[] steps = [("ImageResize", new { width = 20 }), ("Sort", new { field }), ("RenamePattern", new { pattern = "{counter}_{name}{ext}" })];

        ExecutionResult dry = await RunAsync(dir, dryRun: true, steps);
        ExecutionResult live = await RunAsync(dir, steps);

        string[] expected = ["1_b.jpg", "2_a.jpg"];
        live.Jobs.Select(job => job.FileName).Order(StringComparer.Ordinal).Should().Equal(expected);
        dry.Jobs.Select(job => job.FileName).Order(StringComparer.Ordinal).Should().Equal(expected);
        (await RunAsync(dir, dryRun: true, steps[..2])).Jobs.Should().OnlyContain(job => job.PreviewMarker == PreviewMarker.CheckedAtRun, "the order does not depend on what the run writes");
    }

    [Fact]
    public async Task Sort_by_size_after_an_image_step_goes_by_the_new_picture()
    {
        using var dir = new TempDirectory();
        TestFileFactory.CreatePhoto(Path.Combine(Input(dir), "a.jpg"), 40, 30, seed: 1, quality: 20);
        TestFileFactory.CreatePhoto(Path.Combine(Input(dir), "b.jpg"), 400, 300, seed: 1);
        (string, object)[] steps = [("ImageResize", new { width = 400, height = 300, mode = "crop" }), ("ImageConvert", new { format = "png" }), ("Sort", new { field = "size" }), ("RenamePattern", new { pattern = "{counter}{ext}" })];

        ExecutionResult dry = await RunAsync(dir, dryRun: true, steps);
        ExecutionResult live = await RunAsync(dir, steps);

        live.Jobs.OrderBy(job => new FileInfo(job.CurrentPath).Length).Select(job => job.FileName).Should().Equal("1.png", "2.png");
        dry.Jobs.Should().OnlyContain(job => job.PreviewMarker == PreviewMarker.Unresolved);
    }

    [Fact]
    public async Task File_dates_read_after_an_image_step_are_those_of_the_original()
    {
        using var dir = new TempDirectory();
        string photo = Photo(dir, "a.jpg", Early);
        long before = new FileInfo(photo).Length;
        string created = File.GetCreationTimeUtc(photo).ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
        (string, object)[] dates =
        [
            ("ImageConvert", new { format = "png" }), ("MetadataExtract", new { keys = new[] { "File:ModifiedAt", "File:CreatedAt" } }),
            ("RenamePattern", new { pattern = "{meta:File:ModifiedAt} {meta:File:CreatedAt} {modified:yyyy}{ext}" }),
        ];

        FileJob dry = (await RunAsync(dir, dryRun: true, dates)).Jobs.Should().ContainSingle().Subject;
        FileJob live = (await RunAsync(dir, dates)).Jobs.Should().ContainSingle().Subject;

        live.FileName.Should().Be($"2019-03-04_05-06-07 {created} 2019.png");
        dry.FileName.Should().Be(live.FileName);
        dry.PreviewMarker.Should().Be(PreviewMarker.CheckedAtRun, "the dates are those of a file a dry run may look at");

        FileJob sized = (await RunAsync(dir, ("ImageConvert", new { format = "png" }), ("MetadataExtract", new { keys = new[] { "File:SizeBytes" } }))).Jobs.Single();
        sized.Metadata["File:SizeBytes"].Should().Be(new FileInfo(sized.CurrentPath).Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).And.NotBe(before.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // The working copy here has dates of its own, as one has whose creation date the system does not let anyone set.
    [Theory]
    [InlineData("modifiedAt")]
    [InlineData("createdAt")]
    public async Task Dates_of_a_working_copy_do_not_count(string field)
    {
        using var dir = new TempDirectory();
        var jobs = new List<FileJob>();
        foreach ((string name, DateTime original, DateTime copy) in new[] { ("a.jpg", Late, Early), ("b.jpg", Early, Late) })
        {
            string path = Photo(dir, name, original);
            string content = Photo(dir, "copy-" + name, copy);
            if (OperatingSystem.IsWindows())
            {
                File.SetCreationTimeUtc(path, original);
                File.SetCreationTimeUtc(content, copy);
            }

            jobs.Add(new FileJob { OriginalPath = path, CurrentPath = path, ContentPath = content });
        }

        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        var sort = (IBufferedTransformNode)registry.GetTransform(PipelineBuilder.Node("Sort", new { field }));
        ITransformNode extract = registry.GetTransform(PipelineBuilder.Node("MetadataExtract", new { keys = new[] { $"File:{field}" } }));
        using RunContext context = TestRunContext.Live(dir.StagingRoot);
        foreach (FileJob job in jobs)
        {
            await extract.TransformAsync(job, context);
            await ((ITransformNode)sort).TransformAsync(job, context);
        }

        jobs.Select(job => job.Metadata[$"File:{field}"]).Should().Equal("2021-08-09_10-11-12", "2019-03-04_05-06-07");
        (await sort.FlushAsync(context)).Select(job => job.FileName).Should().Equal("b.jpg", "a.jpg");
    }

    private static string Input(TempDirectory dir) => Path.Combine(dir.Path, "in");

    private static string Photo(TempDirectory dir, string name, DateTime changed)
    {
        string path = Path.Combine(Input(dir), name);
        TestFileFactory.CreatePhoto(path, 60, 40, seed: 1);
        File.SetLastWriteTimeUtc(path, changed);
        return path;
    }

    private static PipelineRunner Runner(TempDirectory dir) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);

    private static Task<ExecutionResult> RunAsync(TempDirectory dir, params (string TypeKey, object Config)[] steps) => RunAsync(dir, dryRun: false, steps);

    private static async Task<ExecutionResult> RunAsync(TempDirectory dir, bool dryRun, params (string TypeKey, object Config)[] steps)
    {
        PipelineBuilder builder = PipelineBuilder.New().AddSource("FolderInput", new { path = Input(dir) });
        foreach ((string typeKey, object config) in steps)
        {
            builder.AddTransform(typeKey, config);
        }

        string output = Path.Combine(dir.Path, Guid.NewGuid().ToString("N"));
        return await Runner(dir).RunAsync(builder.AddOutput("FolderOutput", new { path = output }).Build(), dryRun);
    }
}
