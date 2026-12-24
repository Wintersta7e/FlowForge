using System.Text.Json;
using Avalonia.Headless.XUnit;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Xunit.Abstractions;
using Directory = System.IO.Directory;

namespace FlowForge.Tests.ViewModels;

/// <summary>The two photo jobs, answered on their page and run as they come, against the files on disk.</summary>
[Collection(VisualCollection.Name)]
public sealed class PhotoPageRunTests
{
    private readonly ITestOutputHelper _output;

    public PhotoPageRunTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData("copy", "modified")]
    [InlineData("move", "modified")]
    [InlineData("copy", "fail")]
    [InlineData("move", "fail")]
    public async Task Photo_import_files_by_month_and_a_second_run_writes_nothing(string mode, string withoutDate)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        (string input, string export) = Folders(fixture);
        AddPhotos(input);
        await vm.LoadTemplateCommand.ExecuteAsync("photo-import-by-date");
        Question(vm, "From").Text = input;
        Question(vm, "To").Text = export;
        Question(vm, "Photos without a date taken").Text = withoutDate;
        SetMode(vm, mode);

        await RunAsync(vm);

        string dated = Path.Combine("2026", "05", "2026-05-01_10-20-30_dated.jpg");
        string[] byChange = [Path.Combine("2026", "02", "2026-02-03_04-05-06_unreadable.jpg"), Path.Combine("2026", "03", "2026-03-04_05-06-07_undated.jpg")];
        bool usesFileDate = string.Equals(withoutDate, "modified", StringComparison.Ordinal);
        Names(export).Should().Equal(usesFileDate ? [.. byChange, dated] : [dated]);
        string[] left = string.Equals(mode, "copy", StringComparison.Ordinal) ? ["dated.jpg", Path.Combine("trip", "undated.jpg"), "unreadable.jpg"]
            : usesFileDate ? [] : [Path.Combine("trip", "undated.jpg"), "unreadable.jpg"];
        Names(input).Should().Equal(left);
        vm.ExecutionLog.ErrorCount.Should().Be(usesFileDate ? 0 : 2);
        if (usesFileDate)
        {
            vm.ExecutionLog.Summary.Should().Contain("2 without a date taken");
        }

        AddPhotos(input);
        await AssertNextRunWritesNothingAsync(vm, input, export);
    }

    [AvaloniaFact]
    public async Task Photo_import_shows_the_real_names_once_the_dates_are_read_and_the_run_writes_them()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        (string input, string export) = Folders(fixture);
        AddPhotos(input);
        var photos = TreeSnapshot.Take(input);
        await vm.LoadTemplateCommand.ExecuteAsync("photo-import-by-date");
        Question(vm, "From").Text = input;
        Question(vm, "To").Text = export;

        await vm.DryRunCommand.ExecuteAsync(null);

        vm.ExecutionLog.Summary.Should().Be("Dry run: 3 photos, 3 files would be written, dates taken not read, 3 names decided at the run");
        vm.ExecutionLog.OffersDates.Should().BeTrue();
        string[] guessed = Shown(vm);

        await vm.ReadDatesCommand.ExecuteAsync(null);

        vm.ExecutionLog.Summary.Should().Be("Dry run: 3 photos, 3 files would be written, 2 without a date taken");
        vm.ExecutionLog.OffersDates.Should().BeFalse("the dates are read");
        string[] shown = Shown(vm);
        shown.Should().NotEqual(guessed);
        Names(export).Should().BeEmpty("a dry run writes nothing");

        await RunAsync(vm);

        Shown(vm).Should().Equal(shown);
        string[] written = Names(export);
        written.Should().HaveCount(3).And.Contain(Path.Combine("2026", "05", "2026-05-01_10-20-30_dated.jpg"));
        shown.Should().Equal(written.Select(file => Path.Combine("export", file)), "the names it showed are those on the disk");
        TreeSnapshot.AssertUnchanged(photos, TreeSnapshot.Take(input), _output, "photos");

        await AssertNextRunWritesNothingAsync(vm, input, export);
    }

    [AvaloniaTheory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task Web_export_saves_no_location_and_a_second_run_writes_nothing(string mode)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        (string input, string export) = Folders(fixture);
        AddTagged(input);
        HoldsLocation(Path.Combine(input, "home.jpg")).Should().BeTrue("there is something to take out");
        await vm.LoadTemplateCommand.ExecuteAsync("image-web-export");
        Question(vm, "From").Text = input;
        Question(vm, "To").Text = export;
        SetMode(vm, mode);
        vm.JobPage.WrittenFolders.Should().ContainSingle().Which.What
            .Should().Be("at most 1920 px wide, converted to webp, without the location and camera data stored in the photo");

        await RunAsync(vm);

        Names(export).Should().Equal("home.webp", "plain.webp");
        foreach (string file in Names(export))
        {
            string path = Path.Combine(export, file);
            HoldsLocation(path).Should().BeFalse(file);
            ImageMetadataReader.ReadMetadata(path).OfType<ExifDirectoryBase>().Should().BeEmpty(file);
        }

        Names(input).Should().HaveCount(string.Equals(mode, "copy", StringComparison.Ordinal) ? 2 : 0);

        AddTagged(input);
        await AssertNextRunWritesNothingAsync(vm, input, export);
    }

    private async Task AssertNextRunWritesNothingAsync(MainWindowViewModel vm, string input, string export)
    {
        var photos = TreeSnapshot.Take(input);
        var results = TreeSnapshot.Take(export);

        await RunAsync(vm);

        TreeSnapshot.AssertUnchanged(results, TreeSnapshot.Take(export), _output, "results");
        TreeSnapshot.AssertUnchanged(photos, TreeSnapshot.Take(input), _output, "photos");
    }

    private async Task RunAsync(MainWindowViewModel vm)
    {
        await vm.RunCommand.ExecuteAsync(null);
        _output.WriteLine($"[page] {vm.ExecutionLog.Summary}");
        vm.ExecutionLog.Summary.Should().StartWith("Run complete");
    }

    private static (string Input, string Export) Folders(MainWindowFixture fixture) =>
        (Path.Combine(fixture.Temp.Path, "photos"), Directory.CreateDirectory(Path.Combine(fixture.Temp.Path, "export")).FullName);

    private static void AddPhotos(string input)
    {
        Add("dated.jpg", "2026:05:01 10:20:30", new DateTime(2026, 6, 7, 8, 9, 10, DateTimeKind.Local));
        Add(Path.Combine("trip", "undated.jpg"), null, new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local));
        Add("unreadable.jpg", "sometime in May 26", new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Local));

        void Add(string name, string? taken, DateTime changed)
        {
            string path = Path.Combine(input, name);
            DatedPhoto.Jpeg(path, original: taken);
            File.SetLastWriteTime(path, changed);
        }
    }

    private static void AddTagged(string input)
    {
        TestFileFactory.CreateTaggedImage(Path.Combine(input, "home.jpg"), 64, 48, camera: "Maker", latitudeRef: "N");
        TestFileFactory.CreateTestPng(Path.Combine(input, "plain.png"), 32, 32);
    }

    private static bool HoldsLocation(string path) => ImageMetadataReader.ReadMetadata(path).OfType<GpsDirectory>().Any();

    private static string[] Names(string folder) => [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Select(file => Path.GetRelativePath(folder, file)).Order(StringComparer.Ordinal)];

    private static string[] Shown(MainWindowViewModel vm) =>
        [.. vm.ExecutionLog.Entries.Select(entry => entry.DestinationText).OfType<string>().Order(StringComparer.Ordinal)];

    private static void SetMode(MainWindowViewModel vm, string mode) =>
        vm.Editor.Nodes.Single(node => node.TypeKey is "FolderOutput").Config["mode"] = JsonSerializer.SerializeToElement(mode);

    private static PageQuestionViewModel Question(MainWindowViewModel vm, string label) =>
        vm.JobPage.Questions.Single(question => string.Equals(question.Label, label, StringComparison.Ordinal));
}
