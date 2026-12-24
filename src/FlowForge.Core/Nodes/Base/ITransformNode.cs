using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;

namespace FlowForge.Core.Nodes.Base;

/// <summary>
/// Transforms a single FileJob. Returns the same job (mutated), a new job,
/// multiple jobs (fan-out), or empty to drop the file from the pipeline.
/// Every job returned after the first must come from <c>context.Branch(job)</c>;
/// the run stops on an extra job made any other way. A branch made and not returned
/// counts as never delivered, so a move keeps the original.
/// </summary>
public interface ITransformNode
{
    string TypeKey { get; }

    /// <summary>True when the names this step, as configured, gives can put files into folders.</summary>
    bool MakesFolders => false;

    void Configure(IDictionary<string, JsonElement> config);
    Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default);
}
