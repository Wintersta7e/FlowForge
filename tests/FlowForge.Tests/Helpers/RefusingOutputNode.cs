using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Tests.Helpers;

/// <summary>An output node that refuses every destination and counts the deliveries it is still asked for.</summary>
public sealed class RefusingOutputNode : IOutputNode
{
    public const string RegisteredTypeKey = "RefusingOutput";
    public const string RefusalMessage = "RefusingOutput: destination refused";

    private int _consumeCalls;

    public string TypeKey => RegisteredTypeKey;

    public bool MovesOriginals => false;

    public string? ReplacesFilesIn => null;

    public int ConsumeCalls => Volatile.Read(ref _consumeCalls);

    public void Configure(IDictionary<string, JsonElement> config)
    {
    }

    public Task<DestinationClaim?> ClaimDestinationAsync(FileJob job, RunContext context, CancellationToken ct = default) => throw new IOException(RefusalMessage);

    public Task ConsumeAsync(FileJob job, DestinationClaim? claim, RunContext context, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _consumeCalls);
        return Task.CompletedTask;
    }
}
