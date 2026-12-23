using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// Stands in for another program writing the input during the run: the original grows, or keeps its length
/// and gets a later write time.
/// </summary>
internal sealed class OriginalChangingTransform(bool grows) : ITransformNode
{
    public const string RegisteredTypeKey = "OriginalChanging";

    public string TypeKey => RegisteredTypeKey;

    public void Configure(IDictionary<string, JsonElement> config)
    {
    }

    public async Task<IEnumerable<FileJob>> TransformAsync(FileJob job, RunContext context, CancellationToken ct = default)
    {
        DateTime written = File.GetLastWriteTimeUtc(job.OriginalPath);
        if (grows)
        {
            await File.AppendAllTextAsync(job.OriginalPath, " AND MORE", ct);
        }

        File.SetLastWriteTimeUtc(job.OriginalPath, grows ? written : written.AddSeconds(5));
        return [job];
    }
}
