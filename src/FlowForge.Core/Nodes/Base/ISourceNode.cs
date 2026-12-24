using System.Text.Json;
using FlowForge.Core.Models;

namespace FlowForge.Core.Nodes.Base;

/// <summary>Produces a stream of FileJobs from an external source (folder, picker, etc.).</summary>
public interface ISourceNode
{
    string TypeKey { get; }

    /// <summary>The folder this source, as configured, reads with all its subfolders, or null when it reads none that way.</summary>
    string? ReadsTreeOf => null;

    void Configure(IDictionary<string, JsonElement> config);
    IAsyncEnumerable<FileJob> ProduceAsync(CancellationToken ct = default);
}
