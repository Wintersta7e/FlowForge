using FlowForge.Core.Execution;
using FlowForge.Tests.Helpers;
using FluentAssertions;

namespace FlowForge.Tests.Execution;

public class HardLinkTests
{
    [Fact]
    public async Task Second_name_is_the_same_file()
    {
        using var dir = new TempDirectory();
        string file = Path.Combine(dir.Path, "a.txt");
        string second = Path.Combine(dir.Path, "b.txt");
        await File.WriteAllTextAsync(file, "A");

        HardLink.TryCreate(file, second).Should().BeTrue();

        await File.WriteAllTextAsync(file, "written under the first name");
        (await File.ReadAllTextAsync(second)).Should().Be("written under the first name");
    }

    /// <summary>Longer than the 260 characters Windows takes by default.</summary>
    [Fact]
    public async Task Path_may_be_long()
    {
        using var dir = new TempDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(dir.Path, new string('x', 120), new string('y', 120))).FullName;
        string file = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(file, "A");

        HardLink.TryCreate(file, Path.Combine(folder, "b.txt")).Should().BeTrue();
    }

    [Fact]
    public async Task Name_that_is_taken_is_refused()
    {
        using var dir = new TempDirectory();
        string file = Path.Combine(dir.Path, "a.txt");
        string taken = Path.Combine(dir.Path, "b.txt");
        await File.WriteAllTextAsync(file, "A");
        await File.WriteAllTextAsync(taken, "someone else's");

        Action link = () => HardLink.TryCreate(file, taken);
        Action move = () => HardLink.MoveToFreeName(file, taken);

        link.Should().Throw<IOException>().WithMessage("*appeared during the run*");
        move.Should().Throw<IOException>();
        (await File.ReadAllTextAsync(taken)).Should().Be("someone else's");
    }
}
