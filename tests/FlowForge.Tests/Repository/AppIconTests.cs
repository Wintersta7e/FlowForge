using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Repository;

/// <summary>
/// The app's icon files: <c>icon.ico</c> brings every size Windows asks for, so none is shrunk from another, and
/// neither file carries text, which picture tools like to leave behind.
/// </summary>
public class AppIconTests
{
    private static readonly int[] Sizes = [256, 128, 64, 48, 32, 24, 16];

    private readonly ITestOutputHelper _output;

    public AppIconTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Ico_holds_every_size_once_and_each_picture_has_the_size_listed()
    {
        List<IconFile> pictures = IconFile.Read(Asset("icon.ico"));
        pictures.ForEach(picture => _output.WriteLine($"listed={picture.ListedSize} own={picture.OwnSize} png={picture.IsPng} bytes={picture.Content.Length}"));

        pictures.Select(picture => picture.ListedSize).Should().Equal(Sizes);
        pictures.Select(picture => picture.OwnSize).Should().Equal(Sizes.Select(size => (size, size)));
    }

    [Fact]
    public void Icon_files_carry_no_text()
    {
        List<byte[]> pictures = [File.ReadAllBytes(Asset("icon.png"))];
        pictures.AddRange(IconFile.Read(Asset("icon.ico")).Where(picture => picture.IsPng).Select(picture => picture.Content));
        var chunks = pictures.Select(picture => PictureReader.PngChunks(picture).Select(chunk => chunk.Type).ToList()).ToList();
        chunks.ForEach(types => _output.WriteLine(string.Join(' ', types.Distinct(StringComparer.Ordinal))));

        chunks.Should().HaveCount(2, "the big picture and the 256 px one in the .ico are PNG");
        chunks.SelectMany(types => types).Should().NotContain(["tEXt", "iTXt", "zTXt", "eXIf"]);
    }

    private static string Asset(string name) => RepoRoot.Combine("src", "FlowForge.UI", "Assets", name);
}
