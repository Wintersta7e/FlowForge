using System.Text.Json;
using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Nodes;

public class MetadataExtractNodeTests
{
    private static Dictionary<string, JsonElement> MakeConfig(object config)
    {
        string json = JsonSerializer.Serialize(config);
        var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    [Fact]
    public async Task File_SizeBytes_extracts_numeric_string()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "testfile.txt");
        File.WriteAllText(filePath, "some content here");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "File:SizeBytes" } }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().HaveCount(1);
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().ContainKey("File:SizeBytes");
        resultJob.Metadata["File:SizeBytes"].Should().NotBeNullOrWhiteSpace();
        long.TryParse(resultJob.Metadata["File:SizeBytes"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long size).Should().BeTrue();
        size.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task File_CreatedAt_extracts_formatted_date()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "testfile.txt");
        File.WriteAllText(filePath, "content");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "File:CreatedAt" } }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().HaveCount(1);
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().ContainKey("File:CreatedAt");
        string createdAt = resultJob.Metadata["File:CreatedAt"];
        createdAt.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}$");
    }

    [Fact]
    public async Task File_ModifiedAt_extracts_formatted_date()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "testfile.txt");
        File.WriteAllText(filePath, "content");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "File:ModifiedAt" } }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().HaveCount(1);
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().ContainKey("File:ModifiedAt");
        string modifiedAt = resultJob.Metadata["File:ModifiedAt"];
        modifiedAt.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}$");
    }

    [Fact]
    public async Task EXIF_key_on_non_EXIF_file_returns_null_and_logs_warning()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "plaintext.txt");
        File.WriteAllText(filePath, "this is not an image");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "EXIF:DateTaken" } }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().HaveCount(1);
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().NotContainKey("EXIF:DateTaken");
        resultJob.NodeLog.Should().Contain(l => l.Contains("WARNING") && l.Contains("EXIF:DateTaken"));
    }

    [Fact]
    public async Task Truncated_jpeg_fails_the_job_with_a_reason_through_the_runner()
    {
        using var dir = new TempDirectory();
        await File.WriteAllBytesAsync(Path.Combine(dir.Path, "x.jpg"), new byte[] { 0xFF, 0xD8, 0x01, 0x02, 0x03 });

        PipelineGraph pipeline = PipelineBuilder
            .New("Truncated JPEG Test")
            .AddSource("FolderInput", new { path = dir.Path, recursive = false, filter = "*.jpg" })
            .AddTransform("MetadataExtract", new { keys = new[] { "EXIF:DateTaken" } })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "copy" })
            .Build();

        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, maxConcurrency: 2, stagingRoot: dir.StagingRoot);
        ExecutionResult result = await runner.RunAsync(pipeline, dryRun: false);

        result.Failed.Should().Be(1);
        result.Jobs.Single().ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Missing_key_prefix_returns_null_and_logs_warning()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "testfile.txt");
        File.WriteAllText(filePath, "content");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "UnknownPrefix:Something" } }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().HaveCount(1);
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().NotContainKey("UnknownPrefix:Something");
        resultJob.NodeLog.Should().Contain(l => l.Contains("WARNING") && l.Contains("UnknownPrefix:Something"));
    }

    [Fact]
    public void Empty_keys_array_throws_NodeConfigurationException()
    {
        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        Dictionary<string, JsonElement> config = MakeConfig(new { keys = Array.Empty<string>() });

        Action act = () => node.Configure(config);

        act.Should().Throw<NodeConfigurationException>();
    }

    [Fact]
    public void Keys_as_comma_separated_string_is_accepted()
    {
        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);

        string json = JsonSerializer.Serialize(new { keys = "File:SizeBytes, EXIF:DateTaken" });
        var doc = JsonDocument.Parse(json);
        var config = doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());

        Action act = () => node.Configure(config);

        act.Should().NotThrow();
    }

    [Fact]
    public void Keys_as_number_throws_NodeConfigurationException()
    {
        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);

        string json = JsonSerializer.Serialize(new { keys = 42 });
        var doc = JsonDocument.Parse(json);
        var config = doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());

        Action act = () => node.Configure(config);

        act.Should().Throw<NodeConfigurationException>();
    }

    [Fact]
    public void Keys_as_null_throws_NodeConfigurationException()
    {
        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);

        string json = """{"keys": null}""";
        var doc = JsonDocument.Parse(json);
        var config = doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());

        Action act = () => node.Configure(config);

        act.Should().Throw<NodeConfigurationException>();
    }

    [Fact]
    public async Task Non_existent_file_returns_null_for_each_key_with_warnings()
    {
        string fakePath = Path.Combine(Path.GetTempPath(), "does_not_exist_" + Guid.NewGuid().ToString("N") + ".txt");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "File:SizeBytes", "EXIF:DateTaken" } }));

        var job = new FileJob
        {
            OriginalPath = fakePath,
            CurrentPath = fakePath,
            ContentPath = fakePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().HaveCount(1);
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().BeEmpty();
        resultJob.NodeLog.Should().Contain(l => l.Contains("WARNING") && l.Contains("File:SizeBytes"));
        resultJob.NodeLog.Should().Contain(l => l.Contains("WARNING") && l.Contains("EXIF:DateTaken"));
    }

    [Fact]
    public async Task Multiple_keys_populate_metadata_correctly()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "multikey.txt");
        File.WriteAllText(filePath, "test data for multiple keys");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "File:SizeBytes", "File:CreatedAt", "File:ModifiedAt" } }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Live());

        result.Should().HaveCount(1);
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().HaveCount(3);
        resultJob.Metadata.Should().ContainKey("File:SizeBytes");
        resultJob.Metadata.Should().ContainKey("File:CreatedAt");
        resultJob.Metadata.Should().ContainKey("File:ModifiedAt");
        resultJob.NodeLog.Should().Contain(l => l.Contains("extracted 3 keys"));
    }

    [Fact]
    public async Task CancellationToken_cancelled_throws_OperationCanceledException()
    {
        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "File:SizeBytes" } }));

        var job = new FileJob
        {
            OriginalPath = Path.Combine(Path.GetTempPath(), "test.txt"),
            CurrentPath = Path.Combine(Path.GetTempPath(), "test.txt"),
            ContentPath = Path.Combine(Path.GetTempPath(), "test.txt")
        };

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => node.TransformAsync(job, TestRunContext.Live(), ct: cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Dry_run_reads_file_keys_only()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreateTaggedImage(filePath, 8, 8, dateTaken: "2024:05:06 07:08:09");

        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys = new[] { "File:SizeBytes", "EXIF:DateTaken" } }));
        (await node.TransformAsync(new FileJob { OriginalPath = filePath, CurrentPath = filePath, ContentPath = filePath }, TestRunContext.Live()))
            .Single().Metadata.Should().ContainKey("EXIF:DateTaken", "a live run reads the file's EXIF");

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, TestRunContext.Dry());

        result.Should().ContainSingle();
        FileJob resultJob = result.First();
        resultJob.Metadata.Should().ContainKey("File:SizeBytes")
            .WhoseValue.Should().Be(new FileInfo(filePath).Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        resultJob.Metadata.Should().NotContainKey("EXIF:DateTaken", "a dry run opens no file content");
    }

    // A camera may write any character into its tags; the same file must give the same name everywhere.
    [Fact]
    public async Task Tag_becomes_text_every_system_takes_in_a_name()
    {
        using var dir = new TempDirectory();
        string photo = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreateTaggedImage(photo, 8, 8, camera: "A/B:C\\D|\"E\"<F>?*\u0001 ", dateTaken: "2024:05:06 07:08:09");

        FileJob job = await ReadAsync(photo, "EXIF:CameraModel", "EXIF:DateTaken");

        job.Metadata["EXIF:CameraModel"].Should().Be("A_B_C_D__E__F____");
        job.Metadata["EXIF:DateTaken"].Should().Be("2024_05_06 07_08_09");
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("")]
    public async Task Number_in_a_tag_is_written_the_same_in_every_language(string language)
    {
        using var dir = new TempDirectory();
        string focal = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreateTestImage(focal, 8, 8);
        byte[] picture = await File.ReadAllBytesAsync(focal);

        // A directory that points to that of the exposure, whose one entry is a focal length of 42/10.
        byte[] exif =
        [
            .. "Exif\0\0II*\0"u8, 8, 0, 0, 0,
            1, 0, 0x69, 0x87, 4, 0, 1, 0, 0, 0, 26, 0, 0, 0, 0, 0, 0, 0,
            1, 0, 0x0A, 0x92, 5, 0, 1, 0, 0, 0, 44, 0, 0, 0, 0, 0, 0, 0,
            42, 0, 0, 0, 10, 0, 0, 0,
        ];
        await File.WriteAllBytesAsync(focal, [.. picture[..2], 0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif, .. picture[2..]]);
        System.Globalization.CultureInfo before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(language);

            FileJob located = await ReadAsync(TestFileFactory.ImageFixturePath("photo-tagged.jpg"), "EXIF:GPS");
            FileJob close = await ReadAsync(focal, "EXIF:FocalLength");

            located.Metadata["EXIF:GPS"].Should().Be("10.500000,-130.250000");
            close.Metadata["EXIF:FocalLength"].Should().Be("4.2 mm");
            System.Globalization.CultureInfo.CurrentCulture.Name.Should().Be(language, "the rest of the app keeps its own");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("http://ns.adobe.com/xap/1.0/\0<not xml")]
    [InlineData("http://ns.adobe.com/xmp/extension/\00123456789ABCDEF0123456789ABCDEF\0\0\0\u0008\0\0\0\0<not xml")]
    public async Task Xmp_block_that_cannot_be_read_costs_only_its_own_tags(string block)
    {
        using var dir = new TempDirectory();
        string photo = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreateTaggedImage(photo, 8, 8, camera: "Plain", dateTaken: "2024:05:06 07:08:09");
        byte[] picture = await File.ReadAllBytesAsync(photo);
        byte[] xmp = System.Text.Encoding.Latin1.GetBytes(block);
        await File.WriteAllBytesAsync(photo, [.. picture[..2], 0xFF, 0xE1, 0, (byte)(xmp.Length + 2), .. xmp, .. picture[2..]]);

        FileJob job = await ReadAsync(photo, "EXIF:CameraModel", "EXIF:DateTaken", "File:SizeBytes", "EXIF:File Name", "EXIF:Detected File Type Name");

        job.Metadata["EXIF:CameraModel"].Should().Be("Plain");
        job.Metadata["EXIF:DateTaken"].Should().Be("2024_05_06 07_08_09");
        job.Metadata["EXIF:File Name"].Should().Be("photo.jpg");
        job.Metadata["EXIF:Detected File Type Name"].Should().Be("JPEG");
        job.NodeLog.Should().ContainSingle(line => line == "MetadataExtract: WARNING — the XMP data of 'photo.jpg' could not be read; the other tags were");
    }

    [Fact]
    public async Task Photo_with_readable_xmp_says_nothing_of_it()
    {
        FileJob job = await ReadAsync(TestFileFactory.ImageFixturePath("photo-tagged.jpg"), "EXIF:GPS");

        job.NodeLog.Should().NotContain(line => line.Contains("XMP", StringComparison.Ordinal));
    }

    /// <summary>
    /// XMP text with a stray control character, which the library repairs, and one it has an error of its own for. Neither
    /// may stop the file.
    /// </summary>
    [Theory]
    [InlineData("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description xmlns:dc='http://purl.org/dc/elements/1.1/' dc:source='Caf\u00e9\u0001'/></rdf:RDF></x:xmpmeta>", true)]
    [InlineData("\0\0\0\0\0\0", false)]
    public async Task Text_the_library_stumbles_over_does_not_stop_the_file(string xmp, bool readable)
    {
        using var dir = new TempDirectory();
        string photo = Path.Combine(dir.Path, "photo.tif");
        await File.WriteAllBytesAsync(photo, DatedPhoto.Exif("2024:05:06 07:08:09", xmp: xmp));

        FileJob job = await ReadAsync(photo, "EXIF:DateTaken", "EXIF:Detected File Type Name");
        PhotoDate date = await PhotoDate.ReadAsync(photo, PhotoDate.Open, CancellationToken.None);

        job.Status.Should().NotBe(FileJobStatus.Failed);
        job.Metadata.ContainsKey("EXIF:DateTaken").Should().Be(readable);
        job.Metadata.ContainsKey("EXIF:Detected File Type Name").Should().Be(readable);
        date.Unreadable.Should().Be(!readable);
    }

    private static async Task<FileJob> ReadAsync(string photo, params string[] keys)
    {
        var node = new MetadataExtractNode(NullLogger<MetadataExtractNode>.Instance);
        node.Configure(MakeConfig(new { keys }));
        return (await node.TransformAsync(new FileJob { OriginalPath = photo, CurrentPath = photo, ContentPath = photo }, TestRunContext.Live())).Single();
    }
}
