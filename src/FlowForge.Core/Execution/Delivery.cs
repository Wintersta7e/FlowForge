using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Core.Execution;

/// <summary>One claimed job waiting for its output to deliver it.</summary>
internal sealed record Delivery(FileJob Job, IOutputNode Output, DestinationClaim? Claim);
