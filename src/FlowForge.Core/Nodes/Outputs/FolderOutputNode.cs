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
        new ConfigField("sourceBasePath", ConfigFieldType.FolderPath, Label: "Source Base Path", Description: "Root path for computing relative subdirectories"),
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

    /// <summary>Waits until the disk holds all of a delivery. A test puts its own in place to see which deliveries wait.</summary>
    internal Action<FileStream> FlushToDisk { get; init; } = static file => RandomAccess.FlushToDisk(file.SafeFileHandle);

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
        string destinationDir = _path;

        if (_preserveStructure && !string.IsNullOrEmpty(_sourceBasePath))
        {
            string? originalDir = Path.GetDirectoryName(job.OriginalPath);
            if (originalDir != null)
            {
                // A file outside the base folder is delivered flat.
                string resolvedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(originalDir));
                string resolvedBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_sourceBasePath));
                if (PathGuard.IsWithinResolvedDirectory(resolvedDir, resolvedBase))
                {
                    destinationDir = Path.Combine(_path, Path.GetRelativePath(resolvedBase, resolvedDir));
                }
            }
        }

        string destinationPath = Path.Combine(destinationDir, fileName);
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
                : $"FolderOutput: '{Path.GetFileName(destinationPath)}' is already delivered in this run; using '{Path.GetFileName(claim.Path)}'");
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

    public async Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default)
    {
        if (claim is null)
        {
            throw new InvalidOperationException("FolderOutput: no destination was claimed for this job.");
        }

        ct.ThrowIfCancellationRequested();

        if (context.DryRun)
        {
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
        Directory.CreateDirectory(destinationDir);
        await DeliverAsync(job, claim, context.OriginalsMayGo, ct).ConfigureAwait(false);

        // The run deletes a moved original only once every delivery of it is in place.
        if (MovesOriginals)
        {
            context.Lineages.RecordMove(job);
        }

        job.CurrentPath = claim.Path;
        job.NodeLog.Add($"FolderOutput: → '{claim.Path}' ({_mode})");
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
    /// so a cancelled or failed copy leaves an existing destination untouched. With <paramref name="originalMayGo"/>
    /// the content is on disk before the rename.
    /// </summary>
    private async Task DeliverAsync(FileJob job, DestinationClaim claim, bool originalMayGo, CancellationToken ct)
    {
        string destinationPath = claim.Path;
        string tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            FileStream sourceStream = new(job.ContentPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using (sourceStream.ConfigureAwait(false))
            {
                FileStream tempStream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using (tempStream.ConfigureAwait(false))
                {
                    await sourceStream.CopyToAsync(tempStream, ct).ConfigureAwait(false);
                    if (originalMayGo)
                    {
                        // The run may delete the original next, so a power cut must not leave the copy only in memory.
                        await tempStream.FlushAsync(ct).ConfigureAwait(false);
                        FlushToDisk(tempStream);
                    }
                }
            }

            // Restore original timestamps on the copy
            var sourceInfo = new FileInfo(job.ContentPath);
            File.SetCreationTimeUtc(tempPath, sourceInfo.CreationTimeUtc);
            File.SetLastWriteTimeUtc(tempPath, sourceInfo.LastWriteTimeUtc);

            if (claim.Kind == ClaimKind.ReplaceWithBackup)
            {
                if (File.Exists(claim.BackupPath))
                {
                    throw new IOException($"FolderOutput: backup '{claim.BackupPath}' appeared during the run; refusing to replace it.");
                }

                // Where links work, a backup that appears after that check still fails instead of being replaced.
                if (HardLink.TryCreate(destinationPath, claim.BackupPath!))
                {
                    File.Move(tempPath, destinationPath, overwrite: true);
                }
                else
                {
                    File.Replace(tempPath, destinationPath, claim.BackupPath);
                }

                job.NodeLog.Add($"FolderOutput: Backed up '{destinationPath}' → '{claim.BackupPath}'");
            }
            else if (claim.Kind == ClaimKind.Replace)
            {
                File.Move(tempPath, destinationPath, overwrite: true);
            }
            else if (!HardLink.TryCreate(tempPath, destinationPath))
            {
                // A new claim fails on a destination that appeared meanwhile, leaving it intact.
                File.Move(tempPath, destinationPath, overwrite: false);
            }
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "FolderOutput: could not delete temporary file {TempPath}", tempPath);
            }
        }
    }
}
