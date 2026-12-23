using FlowForge.UI.ViewModels;
using FluentAssertions;

namespace FlowForge.Tests.ViewModels;

/// <summary>The rule is passed in, so both ways of comparing folder names are checked on every system.</summary>
public class SharedAnswerTests
{
    private const StringComparison Windows = StringComparison.OrdinalIgnoreCase;
    private const StringComparison Elsewhere = StringComparison.Ordinal;

    [Theory]
    [InlineData(Windows, @"C:\Export")]
    [InlineData(Elsewhere, null)]
    public void Folders_that_differ_in_letter_case_only(StringComparison folderNames, string? expected)
    {
        (string, string?)[] settings = [(@"C:\Export\FULL", "full"), (@"c:\export\web", "web")];

        SharedAnswer.Of(settings, isFolder: true, folderNames).Should().Be(expected);
    }

    [Theory]
    [InlineData(Windows)]
    [InlineData(Elsewhere)]
    public void Folders_that_differ_in_more_are_set_separately(StringComparison folderNames)
    {
        SharedAnswer.Of([("/export/full", "full"), ("/other/web", "web")], isFolder: true, folderNames).Should().BeNull();
        SharedAnswer.Of([("/export/full", "full"), ("/export/thumbs", "web")], isFolder: true, folderNames).Should().BeNull();
        SharedAnswer.Of([("/export/full", "full"), ("/export/web", "web")], isFolder: true, folderNames).Should().Be("/export");
    }

    [Fact]
    public void Only_folders_are_compared_like_folders()
    {
        SharedAnswer.Of([("{Name}", null), ("{name}", null)], isFolder: false, Windows).Should().BeNull();
    }

    [Fact]
    public void The_app_compares_as_its_system_does()
    {
        SharedAnswer.FolderNames.Should().Be(OperatingSystem.IsWindows() ? Windows : Elsewhere);
    }
}
