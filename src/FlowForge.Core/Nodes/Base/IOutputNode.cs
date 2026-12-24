using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;

namespace FlowForge.Core.Nodes.Base;

/// <summary>Consumes FileJobs and writes final output (copy to folder, in-place, etc.).</summary>
public interface IOutputNode
{
    string TypeKey { get; }

    /// <summary>
    /// True when this output, as configured, has the run delete an original once every delivery of it is in place, so a
    /// dry run says what becomes of the originals that can reach it.
    /// </summary>
    bool MovesOriginals { get; }

    /// <summary>
    /// The folder whose existing files this output, as configured, may replace, or null when it replaces none, so a dry
    /// run does not promise that an original in it stays as it is.
    /// </summary>
    string? ReplacesFilesIn { get; }

    /// <summary>The folder this output, as configured, saves in or below, or null when it saves nowhere.</summary>
    string? SavesIn => null;

    /// <summary>
    /// The folder a file directly in <paramref name="inputFolder"/> is saved in when no step gives it another name, or null
    /// when this output saves nowhere.
    /// </summary>
    string? FolderFor(string inputFolder) => SavesIn;

    void Configure(IDictionary<string, JsonElement> config);

    /// <summary>
    /// Decides where the job's file goes before any delivery starts, or returns null when this output writes
    /// no file. The runner calls it one job at a time, in input order; it reads the file system and never
    /// writes. Throws to refuse the destination. A job whose claim is <see cref="ClaimKind.AlreadyThere"/> ends
    /// here: it is never handed to <see cref="ConsumeAsync"/>.
    /// </summary>
    Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default);

    /// <summary>Delivers the job to the destination <see cref="ClaimDestinationAsync"/> returned for it.</summary>
    Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default);
}
