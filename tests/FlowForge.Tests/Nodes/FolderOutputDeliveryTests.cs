using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Outputs;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

public class FolderOutputDeliveryTests
{
    private const int CopyBlock = 81920;
    private static readonly byte[] PreviousBytes = Encoding.UTF8.GetBytes("PREVIOUS");

    private readonly ITestOutputHelper _output;

    public FolderOutputDeliveryTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Cancelled_overwrite_keeps_the_previous_destination()
    {
        using var dir = new TempDirectory();
        string output = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(output);
        using var cts = new CancellationTokenSource();

        (string source, NamedPipeServerStream? pipe, Task writer) = EndlessSource(cts.Token);
        string original = Path.Combine(dir.Path, "endless.bin");
        await File.WriteAllTextAsync(original, "NEW");
        string destination = Path.Combine(output, Path.GetFileName(original));
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        FolderOutputNode node = CreateNode(new { path = output, overwrite = true });
        var job = new FileJob { OriginalPath = original, CurrentPath = original, ContentPath = original };
        RunContext context = TestRunContext.Live();
        DestinationClaim? claim = await node.ClaimDestinationAsync(job, context);

        // Only now: the claim asks for the size, and on Windows that question uses up the pipe's one connection.
        job.ContentPath = source;
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));
        Exception? thrown = await Record.ExceptionAsync(() => node.ConsumeAsync(job, claim, context, cts.Token));
        await writer;
        pipe?.Dispose();

        string because = await DescribeAsync(source, thrown, destination, output);
        thrown.Should().BeAssignableTo<OperationCanceledException>(because);
        new FileInfo(destination).Length.Should().Be(PreviousBytes.Length, because);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(PreviousBytes, because);
        Directory.GetFileSystemEntries(output).Should().ContainSingle(because);
    }

    [Fact]
    public async Task Read_error_keeps_the_previous_destination()
    {
        using var dir = new TempDirectory();
        string output = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(output);

        string source = "/proc/self/mem";
        if (OperatingSystem.IsWindows())
        {
            source = Path.Combine(dir.Path, "locked.bin");
            await File.WriteAllBytesAsync(source, new byte[4 * CopyBlock]);
        }

        // On Windows a second handle holds everything after the first block, so the copy's second read fails.
        using FileStream? locker = OperatingSystem.IsWindows()
            ? new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read)
            : null;
        if (OperatingSystem.IsWindows())
        {
            locker!.Lock(CopyBlock, 3 * CopyBlock);
        }

        string destination = Path.Combine(output, Path.GetFileName(source));
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        FolderOutputNode node = CreateNode(new { path = output, overwrite = true });
        var job = new FileJob { OriginalPath = source, CurrentPath = source, ContentPath = source };

        Exception? thrown = await Record.ExceptionAsync(() => ClaimAndConsumeAsync(node, job, TestRunContext.Live()));

        string because = await DescribeAsync(source, thrown, destination, output);
        thrown.Should().BeAssignableTo<IOException>(because);
        new FileInfo(destination).Length.Should().Be(PreviousBytes.Length, because);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(PreviousBytes, because);
        Directory.GetFiles(output, "*.tmp").Should().BeEmpty(because);
    }

    [Fact]
    public async Task Destination_file_link_is_refused()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string output = CreateFolder(dir, "out");
        string outside = CreateFolder(dir, "outside");
        await File.WriteAllTextAsync(Path.Combine(input, "victim.txt"), "NEW");
        string target = Path.Combine(outside, "target.txt");
        await File.WriteAllTextAsync(target, "OUTSIDE");
        string link = Path.Combine(output, "victim.txt");
        LinkFactory.CreateFileSymlink(link, target);

        ExecutionResult result = await RunAsync(dir.StagingRoot, input, new { path = output, mode = "copy", overwrite = true });

        string outsideContent = await File.ReadAllTextAsync(target);
        string? linkTarget = new FileInfo(link).LinkTarget;
        FileJob? job = result.Jobs.Count == 1 ? result.Jobs[0] : null;
        string because = Report(
            $"jobs={result.Jobs.Count} status={job?.Status} error={job?.ErrorMessage}",
            $"outside/target.txt = {outsideContent}",
            $"out/victim.txt -> {linkTarget}");
        result.Jobs.Should().ContainSingle(because);
        job!.Status.Should().Be(FileJobStatus.Failed, because);
        job.ErrorMessage.Should().StartWith("Output 'FolderOutput' failed: FolderOutput: ", because);
        outsideContent.Should().Be("OUTSIDE", because);
        linkTarget.Should().Be(target, because);
    }

    [Fact]
    public async Task Move_deletes_only_the_delivered_path()
    {
        // In to out: the source goes once the copy is in place.
        using (var dir = new TempDirectory())
        {
            string input = CreateFolder(dir, "in");
            string output = CreateFolder(dir, "out");
            await File.WriteAllTextAsync(Path.Combine(input, "f.txt"), "MOVED");

            ExecutionResult result = await RunAsync(dir.StagingRoot, input, new { path = output, mode = "move" });

            string because = await DescribeFolderAsync("in to out", result, input, output);
            result.Succeeded.Should().Be(1, because);
            (await File.ReadAllTextAsync(Path.Combine(output, "f.txt"))).Should().Be("MOVED", because);
            File.Exists(Path.Combine(input, "f.txt")).Should().BeFalse(because);
        }

        // Input and output on one folder: the delivered file is the source, so it stays.
        using (var dir = new TempDirectory())
        {
            string data = CreateFolder(dir, "data");
            await File.WriteAllTextAsync(Path.Combine(data, "f.txt"), "IN PLACE");

            ExecutionResult result = await RunAsync(dir.StagingRoot, data, new { path = data, mode = "move", overwrite = true });

            string because = await DescribeFolderAsync("same folder", result, data);
            result.AlreadyThere.Should().Be(1, because);
            File.Exists(Path.Combine(data, "f.txt")).Should().BeTrue(because);
            (await File.ReadAllTextAsync(Path.Combine(data, "f.txt"))).Should().Be("IN PLACE", because);
        }

        // Input through a linked folder, output on its target: still one file, so it stays.
        using (var dir = new TempDirectory())
        {
            string data = CreateFolder(dir, "data");
            string alias = Path.Combine(dir.Path, "alias");
            await LinkFactory.CreateDirectoryLinkAsync(alias, data);
            await File.WriteAllTextAsync(Path.Combine(data, "f.txt"), "ALIASED");

            ExecutionResult result = await RunAsync(dir.StagingRoot, alias, new { path = data, mode = "move", overwrite = true });

            string because = await DescribeFolderAsync("linked folder", result, data);
            result.AlreadyThere.Should().Be(1, because);
            File.Exists(Path.Combine(data, "f.txt")).Should().BeTrue(because);
            (await File.ReadAllTextAsync(Path.Combine(data, "f.txt"))).Should().Be("ALIASED", because);
        }
    }

    [Fact]
    public async Task Backup_holds_the_previous_bytes_and_keeps_an_older_backup()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string output = CreateFolder(dir, "out");
        string source = Path.Combine(input, "p.txt");
        await File.WriteAllTextAsync(source, "NEW");
        string destination = Path.Combine(output, "p.txt");
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        string backup = destination + ".bak";
        await File.WriteAllTextAsync(backup, "OLDER");
        FolderOutputNode node = CreateNode(new { path = output, overwrite = true, enableBackup = true });
        var job = new FileJob { OriginalPath = source, CurrentPath = source, ContentPath = source };

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        string numbered = Path.Combine(output, "p.txt_1.bak");
        string because = Report(
            $"out/p.txt = {await File.ReadAllTextAsync(destination)}",
            $"out/p.txt.bak = {await File.ReadAllTextAsync(backup)}",
            $"out entries: {string.Join(", ", Directory.GetFileSystemEntries(output).Select(Path.GetFileName))}");
        (await File.ReadAllTextAsync(backup)).Should().Be("OLDER", because);
        File.Exists(numbered).Should().BeTrue(because);
        (await File.ReadAllTextAsync(numbered)).Should().Be("PREVIOUS", because);
        (await File.ReadAllTextAsync(destination)).Should().Be("NEW", because);
        Directory.GetFiles(output, "*.tmp").Should().BeEmpty(because);
    }

    [Fact]
    public async Task Backup_that_appears_after_the_claim_is_kept()
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(CreateFolder(dir, "in"), "p.txt");
        await File.WriteAllTextAsync(source, "NEW");
        string output = CreateFolder(dir, "out");
        string destination = Path.Combine(output, "p.txt");
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        FolderOutputNode node = CreateNode(new { path = output, overwrite = true, enableBackup = true });
        var job = new FileJob { OriginalPath = source, CurrentPath = source, ContentPath = source };
        RunContext context = TestRunContext.Live();
        DestinationClaim? claim = await node.ClaimDestinationAsync(job, context);
        await File.WriteAllTextAsync(destination + ".bak", "SOMEONE ELSE'S");

        Exception? thrown = await Record.ExceptionAsync(() => node.ConsumeAsync(job, claim, context));

        thrown.Should().BeOfType<IOException>();
        (await File.ReadAllTextAsync(destination + ".bak")).Should().Be("SOMEONE ELSE'S");
        (await File.ReadAllBytesAsync(destination)).Should().Equal(PreviousBytes);
        Directory.GetFiles(output, "*.tmp").Should().BeEmpty();
    }

    /// <summary>A file only its owner may open does not become one the whole folder may read.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Replaced_file_keeps_its_rights(bool backup, bool noHardLinks)
    {
        using var dir = new TempDirectory();
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup, noHardLinks: noHardLinks);
        string usual = FileRights.Of(destination);
        FileRights.MakePrivate(destination);
        string rights = FileRights.Of(destination);
        rights.Should().NotBe(usual);

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        (await File.ReadAllTextAsync(destination)).Should().Be("NEW");
        FileRights.Of(destination).Should().Be(rights);
        string[] names = [.. Directory.GetFiles(Path.GetDirectoryName(destination)!).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
        names.Should().Equal(backup ? ["p.txt", "p.txt.bak"] : ["p.txt"]);
        if (backup)
        {
            (await File.ReadAllBytesAsync(destination + ".bak")).Should().Equal(PreviousBytes);
            FileRights.Of(destination + ".bak").Should().Be(rights);
        }
    }

    /// <summary>A photo keeps the day it was made, also where its new rights let nobody change it any more.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task Replacing_file_keeps_its_own_dates(bool backup, bool noHardLinks, bool mayWrite)
    {
        using var dir = new TempDirectory();
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup, noHardLinks: noHardLinks);
        FileRights.MakePrivate(destination, mayWrite);
        var created = new DateTime(2019, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        var written = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetCreationTimeUtc(job.ContentPath, created);
        File.SetLastWriteTimeUtc(job.ContentPath, written);

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        (await File.ReadAllTextAsync(destination)).Should().Be("NEW");
        File.GetLastWriteTimeUtc(destination).Should().Be(written);
        if (OperatingSystem.IsWindows())
        {
            File.GetCreationTimeUtc(destination).Should().Be(created);
        }
    }

    /// <summary>The new file has other bytes, so it must not run with the rights of whoever owned the old one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacing_file_runs_with_nobody_elses_rights(bool backup)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup);
        const UnixFileMode plain = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        const UnixFileMode special = UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit;
        File.SetUnixFileMode(destination, plain | special);
        File.GetUnixFileMode(destination).Should().Be(plain | special);

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        (await File.ReadAllTextAsync(destination)).Should().Be("NEW");
        File.GetUnixFileMode(destination).Should().Be(plain);
    }

    /// <summary>Whoever opens a file in the moment before it has its rights could read on after it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacing_file_is_made_for_its_owner_only(bool backup)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string? made = null;
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup, onMade: file => made = FileRights.Of(file.Name));
        const UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead;
        File.SetUnixFileMode(destination, shared);

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        made.Should().Be((UnixFileMode.UserRead | UnixFileMode.UserWrite).ToString());
        File.GetUnixFileMode(destination).Should().Be(shared);
        (await File.ReadAllTextAsync(destination)).Should().Be("NEW");
    }

    /// <summary>A file with a new name replaces nothing, so it has what every new file in that folder gets.</summary>
    [Fact]
    public async Task File_with_a_new_name_has_the_usual_rights()
    {
        using var dir = new TempDirectory();
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup: false);
        string usual = FileRights.Of(destination);
        File.Delete(destination);

        await ClaimAndConsumeAsync(node, job, TestRunContext.Live());

        (await File.ReadAllTextAsync(destination)).Should().Be("NEW");
        FileRights.Of(destination).Should().Be(usual);
    }

    /// <summary>Looks while the content is still on its way.</summary>
    [Fact]
    public async Task Content_for_a_private_file_is_private_from_the_start()
    {
        using var dir = new TempDirectory();
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup: false);
        FileRights.MakePrivate(destination);
        RunContext context = TestRunContext.Live();
        DestinationClaim? claim = await node.ClaimDestinationAsync(job, context);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        (string source, NamedPipeServerStream? pipe, Task writer) = EndlessSource(cts.Token);
        job.ContentPath = source;

        Task<Exception?> delivery = Record.ExceptionAsync(() => node.ConsumeAsync(job, claim, context, cts.Token));
        FileInfo? underway = null;
        while (underway is not { Length: > 0 } && !delivery.IsCompleted)
        {
            underway = new DirectoryInfo(Path.GetDirectoryName(destination)!).GetFiles("*.tmp").Select(file => new FileInfo(file.FullName)).SingleOrDefault();
            await Task.Yield();
        }

        string rights = FileRights.Of(underway!.FullName);
        await cts.CancelAsync();
        Exception? thrown = await delivery;
        await writer;
        pipe?.Dispose();

        thrown.Should().BeAssignableTo<OperationCanceledException>();
        rights.Should().Be(FileRights.Of(destination));
    }

    /// <summary>The disk gives a file one name only, and the new file cannot take it: the old one has it back.</summary>
    [Fact]
    public async Task Old_file_gets_its_name_back_without_hard_links()
    {
        using var dir = new TempDirectory();
        int renames = 0;
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup: true, noHardLinks: true, renameFile: (from, to) =>
        {
            if (++renames == 2)
            {
                throw new IOException("not today");
            }

            File.Move(from, to);
        });

        Exception? thrown = await Record.ExceptionAsync(() => ClaimAndConsumeAsync(node, job, TestRunContext.Live()));

        thrown.Should().BeOfType<IOException>().Which.Message.Should().Be("not today");
        Directory.GetFiles(Path.GetDirectoryName(destination)!).Should().Equal(destination);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(PreviousBytes);
    }

    /// <summary>As above, but another program takes the name before the old file has it back.</summary>
    [Fact]
    public async Task Old_file_that_lost_its_name_is_kept_and_named()
    {
        using var dir = new TempDirectory();
        int renames = 0;
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup: true, noHardLinks: true, renameFile: (from, to) =>
        {
            if (++renames == 2)
            {
                File.WriteAllText(to, "SOMEONE ELSE'S");
                throw new IOException("not today");
            }

            File.Move(from, to);
        });

        Exception? thrown = await Record.ExceptionAsync(() => ClaimAndConsumeAsync(node, job, TestRunContext.Live()));

        thrown.Should().BeOfType<IOException>().Which.Message.Should().Contain($"'{destination}.bak'").And.Contain("not today");
        (await File.ReadAllBytesAsync(destination + ".bak")).Should().Equal(PreviousBytes);
        (await File.ReadAllTextAsync(destination)).Should().Be("SOMEONE ELSE'S");
        Directory.GetFiles(Path.GetDirectoryName(destination)!).Should().HaveCount(2);
    }

    /// <summary>
    /// Only pretends: real encryption would give whoever runs the tests a key they did not ask for. The new file is asked
    /// for as an encrypted one, and where the disk makes a plain one of it, the old file stays.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Encrypted_file_is_only_replaced_by_an_encrypted_one(bool diskEncrypts)
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(CreateFolder(dir, "in"), "p.txt");
        await File.WriteAllTextAsync(source, "NEW");
        string output = CreateFolder(dir, "out");
        string destination = Path.Combine(output, "p.txt");
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        FileOptions asked = FileOptions.None;
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance)
        {
            IsEncrypted = path => diskEncrypts || string.Equals(path, destination, StringComparison.Ordinal),
            CreateTemporary = (path, options) =>
            {
                asked = options.Options;
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBlock, FileOptions.Asynchronous);
            },
        };
        node.Configure(Config(new { path = output, overwrite = true }));
        var job = new FileJob { OriginalPath = source, CurrentPath = source, ContentPath = source };

        Exception? thrown = await Record.ExceptionAsync(() => ClaimAndConsumeAsync(node, job, TestRunContext.Live()));

        asked.Should().HaveFlag(FileOptions.Encrypted);
        (await File.ReadAllTextAsync(destination)).Should().Be(diskEncrypts ? "NEW" : "PREVIOUS");
        Directory.GetFiles(output).Should().ContainSingle();
        (thrown is null).Should().Be(diskEncrypts);
    }

    /// <summary>The new file has rights that forbid its deletion too, and still does not stay behind.</summary>
    [Fact]
    public async Task Refused_replacement_leaves_no_temporary_file()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup: false);
        string output = Path.GetDirectoryName(destination)!;
        FileRights.MakePrivate(destination, mayWrite: false);
        FileRights.AllowInFolder(output, mayDeleteAnyFile: false);

        Exception? thrown = await Record.ExceptionAsync(() => ClaimAndConsumeAsync(node, job, TestRunContext.Live()));

        FileRights.AllowInFolder(output, mayDeleteAnyFile: true);
        thrown.Should().NotBeNull();
        Directory.GetFiles(output).Should().Equal(destination);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(PreviousBytes);
    }

    /// <summary>Not even its owner may see who has access to the file. A rename would replace it all the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_whose_rights_cannot_be_kept_is_not_replaced(bool backup)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        (FolderOutputNode node, FileJob job, string destination) = await ReplacementAsync(dir, backup);
        FileRights.HideRules(destination);

        Exception? thrown = await Record.ExceptionAsync(() => ClaimAndConsumeAsync(node, job, TestRunContext.Live()));

        _output.WriteLine($"{thrown?.GetType().Name}: {thrown?.Message}");
        thrown.Should().NotBeNull();
        Directory.GetFiles(Path.GetDirectoryName(destination)!).Should().Equal(destination);
        new FileInfo(destination).Length.Should().Be(PreviousBytes.Length, "its content may not be read either");
    }

    /// <summary>The backup is the old file itself, so what Windows keeps beside its bytes is there too.</summary>
    [Fact]
    public async Task Backup_keeps_alternate_streams()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string source = Path.Combine(CreateFolder(dir, "in"), "p.txt");
        await File.WriteAllTextAsync(source, "NEW");
        string output = CreateFolder(dir, "out");
        string destination = Path.Combine(output, "p.txt");
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        await File.WriteAllTextAsync(destination + ":note", "a note");
        FolderOutputNode node = CreateNode(new { path = output, overwrite = true, enableBackup = true });

        await ClaimAndConsumeAsync(node, new FileJob { OriginalPath = source, CurrentPath = source, ContentPath = source }, TestRunContext.Live());

        (await File.ReadAllTextAsync(destination + ".bak:note")).Should().Be("a note");
        (await File.ReadAllTextAsync(destination + ".bak")).Should().Be("PREVIOUS");
        (await File.ReadAllTextAsync(destination)).Should().Be("NEW");
        File.Exists(destination + ":note").Should().BeFalse("the new file has its own");
    }

    /// <summary>Windows lets no file be replaced that another program holds open, or that is read-only.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_that_cannot_be_replaced_gets_no_backup(bool readOnly)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string source = Path.Combine(CreateFolder(dir, "in"), "p.txt");
        await File.WriteAllTextAsync(source, "NEW");
        string output = CreateFolder(dir, "out");
        string destination = Path.Combine(output, "p.txt");
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        FolderOutputNode node = CreateNode(new { path = output, overwrite = true, enableBackup = true });
        var job = new FileJob { OriginalPath = source, CurrentPath = source, ContentPath = source };
        if (readOnly)
        {
            File.SetAttributes(destination, FileAttributes.ReadOnly);
        }

        Exception? thrown;
        using (readOnly ? null : new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            thrown = await Record.ExceptionAsync(() => ClaimAndConsumeAsync(node, job, TestRunContext.Live()));
        }

        File.SetAttributes(destination, FileAttributes.Normal);
        _output.WriteLine($"{thrown?.GetType().Name}: {thrown?.Message}");
        thrown.Should().NotBeNull();
        Directory.GetFiles(output).Should().ContainSingle();
        (await File.ReadAllBytesAsync(destination)).Should().Equal(PreviousBytes);
    }

    [Fact]
    public async Task Linked_destination_directory_is_refused()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string output = CreateFolder(dir, "out");
        string outside = CreateFolder(dir, "outside");
        Directory.CreateDirectory(Path.Combine(input, "sub"));
        await File.WriteAllTextAsync(Path.Combine(input, "sub", "f.txt"), "SUB");
        await LinkFactory.CreateDirectoryLinkAsync(Path.Combine(output, "sub"), outside);

        ExecutionResult result = await RunAsync(dir.StagingRoot,
            new { path = input, recursive = true },
            new { path = output, preserveStructure = true, sourceBasePath = input });

        string[] outsideEntries = Directory.GetFileSystemEntries(outside);
        string because = Report(
            $"jobs={result.Jobs.Count} failed={result.Failed} errors={string.Join(" | ", result.Jobs.Select(j => j.ErrorMessage))}",
            $"outside entries={outsideEntries.Length}: {string.Join(", ", outsideEntries.Select(Path.GetFileName))}");
        result.Jobs.Should().ContainSingle(because).Which.Status.Should().Be(FileJobStatus.Failed, because);
        outsideEntries.Should().BeEmpty(because);
    }

    [Fact]
    public async Task File_outside_the_base_is_delivered_flat()
    {
        using var dir = new TempDirectory();
        string sourceBase = CreateFolder(dir, "in");
        string input = CreateFolder(dir, "input2");
        string output = CreateFolder(dir, "out");
        await File.WriteAllTextAsync(Path.Combine(input, "g.txt"), "FLAT");

        ExecutionResult result = await RunAsync(dir.StagingRoot,
            new { path = input },
            new { path = output, preserveStructure = true, sourceBasePath = sourceBase });

        string[] delivered = Directory.GetFiles(output, "*", SearchOption.AllDirectories);
        string because = Report(
            $"succeeded={result.Succeeded} failed={result.Failed} errors={string.Join(" | ", result.Jobs.Select(j => j.ErrorMessage))}",
            $"out files: {string.Join(", ", delivered.Select(f => Path.GetRelativePath(output, f)))}");
        result.Succeeded.Should().Be(1, because);
        File.Exists(Path.Combine(output, "g.txt")).Should().BeTrue(because);
    }

    /// <summary>A path that gives zeros until the token is cancelled.</summary>
    private static (string Path, NamedPipeServerStream? Pipe, Task Writer) EndlessSource(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ("/dev/zero", null, Task.CompletedTask);
        }

        string name = "flowforge-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        return ($@"\\.\pipe\{name}", pipe, WriteZerosUntilCancelledAsync(pipe, ct));
    }

    private static async Task WriteZerosUntilCancelledAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        byte[] block = new byte[64 * 1024];
        try
        {
            await pipe.WaitForConnectionAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                await pipe.WriteAsync(block, ct);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // The reader cancelling closes the pipe; either way the writer is done.
        }
    }

    /// <summary>A file "NEW" on its way onto one that is there.</summary>
    private static async Task<(FolderOutputNode Node, FileJob Job, string Destination)> ReplacementAsync(
        TempDirectory dir,
        bool backup,
        bool noHardLinks = false,
        Action<string, string>? renameFile = null,
        Action<FileStream>? onMade = null)
    {
        string source = Path.Combine(CreateFolder(dir, "in"), "p.txt");
        await File.WriteAllTextAsync(source, "NEW");
        string output = CreateFolder(dir, "out");
        string destination = Path.Combine(output, "p.txt");
        await File.WriteAllBytesAsync(destination, PreviousBytes);
        var usual = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance)
        {
            LinkBackup = noHardLinks ? (_, _) => false : usual.LinkBackup,
            RenameFile = renameFile ?? usual.RenameFile,
            CreateTemporary = (path, options) =>
            {
                FileStream file = usual.CreateTemporary(path, options);
                onMade?.Invoke(file);
                return file;
            },
        };
        node.Configure(Config(new { path = output, overwrite = true, enableBackup = backup }));
        return (node, new FileJob { OriginalPath = source, CurrentPath = source, ContentPath = source }, destination);
    }

    private static string CreateFolder(TempDirectory dir, string name)
    {
        string path = Path.Combine(dir.Path, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static FolderOutputNode CreateNode(object config)
    {
        var node = new FolderOutputNode(NullLogger<FolderOutputNode>.Instance);
        node.Configure(Config(config));
        return node;
    }

    private static async Task ClaimAndConsumeAsync(FolderOutputNode node, FileJob job, RunContext ctx, CancellationToken ct = default)
    {
        DestinationClaim? claim = await node.ClaimDestinationAsync(job, ctx, ct);
        await node.ConsumeAsync(job, claim, ctx, ct);
    }

    private static Dictionary<string, JsonElement> Config(object config) =>
        JsonSerializer.SerializeToElement(config).EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);

    private static Task<ExecutionResult> RunAsync(string stagingRoot, string input, object outputConfig) =>
        RunAsync(stagingRoot, new { path = input }, outputConfig);

    private static Task<ExecutionResult> RunAsync(string stagingRoot, object inputConfig, object outputConfig)
    {
        var source = new NodeDefinition { TypeKey = "FolderInput", Config = Config(inputConfig) };
        var sink = new NodeDefinition { TypeKey = "FolderOutput", Config = Config(outputConfig) };
        var graph = new PipelineGraph
        {
            Nodes = { source, sink },
            Connections = { new Connection { FromNode = source.Id, ToNode = sink.Id } },
        };
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: stagingRoot);
        return runner.RunAsync(graph);
    }

    private async Task<string> DescribeAsync(string source, Exception? thrown, string destination, string output)
    {
        long length = new FileInfo(destination).Length;
        string content = length <= 64 ? Encoding.UTF8.GetString(await File.ReadAllBytesAsync(destination)) : "(not shown)";
        return Report(
            $"source={source} thrown={thrown?.GetType().Name}: {thrown?.Message}",
            $"destination length={length} content={content}",
            $"out entries: {string.Join(", ", Directory.GetFileSystemEntries(output).Select(Path.GetFileName))}");
    }

    private async Task<string> DescribeFolderAsync(string label, ExecutionResult result, params string[] folders)
    {
        var lines = new List<string> { $"{label}: succeeded={result.Succeeded} failed={result.Failed}" };
        lines.AddRange(result.Jobs.Select(j => $"job {j.Status}: {j.ErrorMessage}"));
        foreach (string folder in folders)
        {
            foreach (string file in Directory.GetFiles(folder))
            {
                lines.Add($"{Path.GetFileName(folder)}/{Path.GetFileName(file)} = {await File.ReadAllTextAsync(file)}");
            }
        }

        return Report([.. lines]);
    }

    private string Report(params string[] lines)
    {
        foreach (string line in lines)
        {
            _output.WriteLine(line);
        }

        return string.Join("; ", lines);
    }
}
