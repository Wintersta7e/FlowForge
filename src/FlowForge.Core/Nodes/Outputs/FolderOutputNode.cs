using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Nodes.Outputs;

public class FolderOutputNode : IOutputNode
{
    private const string NothingSet = "Folder Output: no destination folder is set. Choose the folder to save to under Output Folder ('path' in the pipeline file).";

    private readonly ILogger<FolderOutputNode> _logger;

    public FolderOutputNode(ILogger<FolderOutputNode> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public string TypeKey => "FolderOutput";

    public static IReadOnlyList<ConfigField> ConfigSchema { get; } = new[]
    {
        new ConfigField("path", ConfigFieldType.FolderPath, Label: "Output Folder", Required: true, Description: "Destination folder for processed files"),
        new ConfigField("mode", ConfigFieldType.Select, Label: "Mode", DefaultValue: "copy",
            Options: new[] { "copy", "move" }, OptionsMatchCase: true, Description: "copy: leave the input files unchanged unless the output folder is the input folder or inside it with overwrite on, move: delete each input file once every delivery of it succeeded; the output folder must already exist, and an input file that changes during the run or that another program is still writing is kept"),
        new ConfigField("overwrite", ConfigFieldType.Bool, Label: "Overwrite Existing", DefaultValue: "false", Description: "Replace a file at the destination that differs; one that already holds the same content is left alone, with this on or off"),
        new ConfigField("preserveStructure", ConfigFieldType.Bool, Label: "Preserve Folder Structure", DefaultValue: "false", Description: "Recreate source folder hierarchy in output"),
        new ConfigField("sourceBasePath", ConfigFieldType.FolderPath, Label: "Source Base Path", Description: "Leave empty to keep the folders below the input folder."),
        new ConfigField("enableBackup", ConfigFieldType.Bool, Label: "Backup Before Overwrite", DefaultValue: "false",
            Description: "Create a backup copy of existing destination files before overwriting; an earlier backup is kept and the new one numbered"),
        new ConfigField("backupSuffix", ConfigFieldType.String, Label: "Backup Suffix", DefaultValue: ".bak",
            Description: "File extension appended to backup copies (e.g. .bak, .orig)"),
    };

    private string _path = string.Empty;
    private string _mode = "copy";
    private bool _overwrite;
    private bool _preserveStructure;
    private string _sourceBasePath = string.Empty;
    private bool _enableBackup;
    private string _backupSuffix = ".bak";

    public bool MovesOriginals => string.Equals(_mode, "move", StringComparison.Ordinal);

    public string? ReplacesFilesIn => _overwrite ? _path : null;

    public string? SavesIn => _path;

    /// <summary>Waits until the disk holds all of a delivery. A test puts its own in place to see which deliveries wait.</summary>
    internal Action<FileStream> FlushToDisk { get; init; } = static file => RandomAccess.FlushToDisk(file.SafeFileHandle);

    /// <summary>Gives a file its backup name as a second one, or says that the disk has none. A test puts its own in place.</summary>
    internal Func<string, string, bool> LinkBackup { get; init; } = HardLink.TryCreate;

    /// <summary>Gives a file another name that must be free. A test puts one in place that fails.</summary>
    internal Action<string, string> RenameFile { get; init; } = File.Move;

    /// <summary>Whether Windows keeps a file encrypted. A test says so of a file that is not.</summary>
    internal Func<string, bool> IsEncrypted { get; init; } = static path => File.GetAttributes(path).HasFlag(FileAttributes.Encrypted);

    /// <summary>Makes the temporary file of a delivery. A test sees what is asked of the disk.</summary>
    internal Func<string, FileStreamOptions, FileStream> CreateTemporary { get; init; } = static (path, options) => new FileStream(path, options);

    public void Configure(IDictionary<string, JsonElement> config)
    {
        if (!config.TryGetValue("path", out JsonElement pathElement) ||
            pathElement.ValueKind == JsonValueKind.Null)
        {
            throw new NodeConfigurationException(NothingSet);
        }

        _path = pathElement.GetString()
            ?? throw new NodeConfigurationException(NothingSet);

        if (string.IsNullOrWhiteSpace(_path))
        {
            throw new NodeConfigurationException(NothingSet);
        }

        if (config.TryGetValue("mode", out JsonElement modeElement))
        {
            _mode = modeElement.GetString() ?? "copy";
        }

        if (_mode is not "copy" and not "move")
        {
            throw new NodeConfigurationException($"Folder Output: Unknown mode '{_mode}'. Must be 'copy' or 'move'.");
        }

        if (config.TryGetValue("overwrite", out JsonElement overwriteElement))
        {
            _overwrite = overwriteElement.GetBoolean();
        }

        if (config.TryGetValue("preserveStructure", out JsonElement preserveElement))
        {
            _preserveStructure = preserveElement.GetBoolean();
        }

        if (config.TryGetValue("sourceBasePath", out JsonElement basePathElement))
        {
            _sourceBasePath = basePathElement.GetString() ?? string.Empty;
        }

        if (config.TryGetValue("enableBackup", out JsonElement backupElement))
        {
            _enableBackup = backupElement.GetBoolean();
        }

        _logger.LogDebug("FolderOutput: configured with Path={Path}, Mode={Mode}, Overwrite={Overwrite}, PreserveStructure={PreserveStructure}, EnableBackup={EnableBackup}",
            _path, _mode, _overwrite, _preserveStructure, _enableBackup);

        if (config.TryGetValue("backupSuffix", out JsonElement suffixElement))
        {
            string suffix = suffixElement.GetString() ?? ".bak";
            if (suffix.Length < 2 ||
                !suffix.StartsWith('.') ||
                suffix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                suffix.Contains('/') ||
                suffix.Contains('\\'))
            {
                throw new NodeConfigurationException(
                    $"Folder Output: 'backupSuffix' must be a simple file extension (e.g. '.bak'). Got: '{suffix}'");
            }

            _backupSuffix = suffix;
        }
    }

    public async Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        RefuseMoveToMissingFolder();
        string fileName = Path.GetFileName(job.CurrentPath);
        string madeFolders = job.MadeFolders
            ?? throw new InvalidOperationException($"FolderOutput: the new name of '{Path.GetFileName(job.OriginalPath)}' leads out of its folder, so it was not saved.");
        string? keptFolders = KeptFolders(Path.GetDirectoryName(job.OriginalPath), job.SourceRoot);
        if (keptFolders is null)
        {
            job.NodeLog.Add("FolderOutput: Not inside the base folder; saved without its folders.");
        }

        string destinationPath = Path.Combine(_path, keptFolders ?? string.Empty, madeFolders, fileName);
        PathGuard.EnsureWithinDirectory(destinationPath, _path);

        DestinationClaim claim;
        try
        {
            claim = await context.Destinations.ClaimAsync(job, _path, destinationPath, _overwrite, _enableBackup ? _backupSuffix : null, ct).ConfigureAwait(false);
        }
        catch (IOException ex) when (!ex.Message.StartsWith("FolderOutput: ", StringComparison.Ordinal))
        {
            throw new IOException($"FolderOutput: {ex.Message}", ex);
        }

        if (!string.Equals(claim.Path, destinationPath, StringComparison.Ordinal))
        {
            job.NodeLog.Add(claim.Kind == ClaimKind.AlreadyThere
                ? $"FolderOutput: '{Path.GetFileName(destinationPath)}' belongs to another file; looked under '{Path.GetFileName(claim.Path)}'"
                : $"FolderOutput: '{Path.GetFileName(destinationPath)}' is already taken; using '{Path.GetFileName(claim.Path)}'");
        }

        PathGuard.EnsureWithinDirectory(claim.Path, _path);
        if (claim.BackupPath is not null)
        {
            PathGuard.EnsureWithinDirectory(claim.BackupPath, _path);
        }

        if (claim.Kind == ClaimKind.AlreadyThere)
        {
            job.NodeLog.Add($"FolderOutput: '{claim.Path}' is already there with the same content; nothing written");
            if (MovesOriginals)
            {
                job.NodeLog.Add($"Move: kept original '{Path.GetFileName(job.OriginalPath)}': the same content was already there");
            }
        }

        return claim;
    }

    public string? FolderFor(string inputFolder) => Path.Combine(_path, KeptFolders(inputFolder, inputFolder) ?? string.Empty);

    public async Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default)
    {
        if (claim is null)
        {
            throw new InvalidOperationException("FolderOutput: no destination was claimed for this job.");
        }

        ct.ThrowIfCancellationRequested();

        if (context.DryRun)
        {
            // The run may have found out since the claim that the file there is an input that perhaps stays.
            if (claim.Kind is ClaimKind.Replace or ClaimKind.ReplaceWithBackup && job.PreviewClaim?.IsComparedAtRun() == true)
            {
                job.CurrentPath = claim.Path;
                job.NodeLog.Add($"FolderOutput: '{claim.Path}' is a file of this run, replaced only if all of its own results are saved [dry-run]");
                return;
            }

            if (claim.Kind == ClaimKind.ReplaceWithBackup)
            {
                job.NodeLog.Add($"FolderOutput: Would backup '{claim.Path}' → '{claim.BackupPath}' [dry-run]");
            }

            // The name only, in memory: the preview shows the file the live run would write.
            job.CurrentPath = claim.Path;
            if (claim.Kind.IsComparedAtRun())
            {
                job.NodeLog.Add($"FolderOutput: '{claim.Path}' already exists; compared when the run starts [dry-run]");
                return;
            }

            job.NodeLog.Add($"FolderOutput: → '{claim.Path}' ({_mode}) [dry-run]");
            return;
        }

        RefuseMoveToMissingFolder();
        string destinationDir = Path.GetDirectoryName(claim.Path) ?? _path;
        context.CreateFolder(destinationDir);
        await DeliverAsync(job, claim, context, ct).ConfigureAwait(false);

        // The run deletes a moved original only once every delivery of it is in place.
        if (MovesOriginals)
        {
            context.Lineages.RecordMove(job);
        }

        job.CurrentPath = claim.Path;
        job.NodeLog.Add($"FolderOutput: → '{claim.Path}' ({_mode})");
    }

    /// <summary>
    /// The folders of the input that a file in <paramref name="folder"/> keeps: those below the base folder, or without
    /// one, below the folder the input reads. Empty when it keeps none, null when it is not inside the base folder.
    /// </summary>
    private string? KeptFolders(string? folder, string sourceRoot)
    {
        string baseFolder = string.IsNullOrEmpty(_sourceBasePath) ? sourceRoot : _sourceBasePath;
        return _preserveStructure && !string.IsNullOrEmpty(folder) && baseFolder.Length > 0
            ? PathGuard.RelativeWithin(folder, baseFolder)
            : string.Empty;
    }

    /// <summary>
    /// A missing output folder may be a drive that is not connected. Creating it would deliver to the disk
    /// under the mount point and then delete the originals.
    /// </summary>
    private void RefuseMoveToMissingFolder()
    {
        if (MovesOriginals && !Directory.Exists(_path))
        {
            throw new DirectoryNotFoundException($"FolderOutput: output folder '{_path}' does not exist; 'move' never creates it. Create the folder or connect its drive.");
        }
    }

    /// <summary>
    /// Copies the job's content to a temporary name beside the destination, then renames it into place,
    /// so a cancelled or failed copy leaves an existing destination untouched. The new file has the access rights of the
    /// one it replaces. Where the run may let the original go, the content is on disk before the rename and the name
    /// after it.
    /// </summary>
    private async Task DeliverAsync(FileJob job, DestinationClaim claim, RunContext context, CancellationToken ct)
    {
        string destinationPath = claim.Path;
        string tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        bool replaces = (claim.Kind is ClaimKind.Replace or ClaimKind.ReplaceWithBackup) && File.Exists(destinationPath);
        bool encrypted = replaces && IsEncrypted(destinationPath);
        try
        {
            FileStream sourceStream = new(job.ContentPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using (sourceStream.ConfigureAwait(false))
            {
                FileStream tempStream = CreateTemporary(tempPath, AccessRights.NewFile(getsRights: replaces, encrypted ? FileOptions.Encrypted : FileOptions.None));
                await using (tempStream.ConfigureAwait(false))
                {
                    // Before the content, so that nobody reads it who could not read the file there.
                    if (replaces)
                    {
                        if (encrypted && !IsEncrypted(tempPath))
                        {
                            throw new IOException($"FolderOutput: '{destinationPath}' is encrypted and the new file could not be, so it was not replaced.");
                        }

                        AccessRights.Copy(destinationPath, tempStream);
                    }

                    await sourceStream.CopyToAsync(tempStream, ct).ConfigureAwait(false);
                    await tempStream.FlushAsync(ct).ConfigureAwait(false);

                    // The copy keeps the dates. They go through the open file: its rights may not let anyone set them later.
                    var sourceInfo = new FileInfo(job.ContentPath);
                    File.SetCreationTimeUtc(tempStream.SafeFileHandle, sourceInfo.CreationTimeUtc);
                    File.SetLastWriteTimeUtc(tempStream.SafeFileHandle, sourceInfo.LastWriteTimeUtc);
                    if (context.OriginalsMayGo)
                    {
                        // The run may delete the original next, so a power cut must not leave the copy only in memory.
                        FlushToDisk(tempStream);
                    }
                }
            }

            // Asked last, since the copy above may have taken long.
            if (claim.Kind is ClaimKind.Replace or ClaimKind.ReplaceWithBackup)
            {
                context.Lineages.RefuseChanged(destinationPath);
            }

            if (claim.Kind == ClaimKind.ReplaceWithBackup)
            {
                ReplaceWithBackup(tempPath, destinationPath, claim.BackupPath!);
                job.NodeLog.Add($"FolderOutput: Backed up '{destinationPath}' → '{claim.BackupPath}'");
            }
            else if (claim.Kind == ClaimKind.Replace)
            {
                File.Move(tempPath, destinationPath, overwrite: true);
            }
            else
            {
                // A new claim fails on a destination that appeared meanwhile, leaving it intact.
                HardLink.MoveToFreeName(tempPath, destinationPath);
            }

            if (context.OriginalsMayGo)
            {
                context.SyncFolder(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
            }
        }
        finally
        {
            try
            {
                AccessRights.DeleteOwn(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "FolderOutput: could not delete temporary file {TempPath}", tempPath);
            }
        }
    }

    /// <summary>
    /// Gives the file at the destination its backup name, then puts the new file in its place. A backup that appeared
    /// meanwhile is never replaced; only on Linux and macOS, on a disk without hard links, a very short moment remains.
    /// </summary>
    private void ReplaceWithBackup(string newFile, string destinationPath, string backupPath)
    {
        if (!LinkBackup(destinationPath, backupPath))
        {
            RenameToBackup(newFile, destinationPath, backupPath);
            return;
        }

        try
        {
            File.Move(newFile, destinationPath, overwrite: true);
        }
        catch when (File.Exists(destinationPath))
        {
            // Nothing was replaced, and a backup that is the same file as the one it backs up would change with it.
            File.Delete(backupPath);
            throw;
        }
    }

    /// <summary>
    /// Where a file has one name only, the old file is renamed to its backup name and gets its own back when the new
    /// file cannot take it.
    /// </summary>
    private void RenameToBackup(string newFile, string destinationPath, string backupPath)
    {
        // Windows renames a read-only file, but does not replace one.
        if (OperatingSystem.IsWindows() && File.GetAttributes(destinationPath).HasFlag(FileAttributes.ReadOnly))
        {
            throw new IOException($"FolderOutput: '{destinationPath}' is read-only, so it was not replaced.");
        }

        DateTime created = File.GetCreationTimeUtc(newFile);
        RenameFile(destinationPath, backupPath);
        try
        {
            RenameFile(newFile, destinationPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                RenameFile(backupPath, destinationPath);
            }
            catch (Exception stuck) when (stuck is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"FolderOutput: '{destinationPath}' could not be replaced and lost its name; it is kept as '{backupPath}'. {ex.Message}", stuck);
            }

            throw;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                // Windows gives a file that takes a name just freed the creation time of the one that had it.
                File.SetCreationTimeUtc(destinationPath, created);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "FolderOutput: '{Path}' was replaced, but has the creation time of the old file", destinationPath);
            }
        }
    }
}
