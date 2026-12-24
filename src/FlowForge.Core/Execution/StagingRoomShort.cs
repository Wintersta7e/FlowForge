namespace FlowForge.Core.Execution;

/// <summary>
/// The drive of the staging folder may have too little room for this run, which goes on.
/// <paramref name="Message"/> says so in full, in the words the log has.
/// </summary>
public sealed record StagingRoomShort(string Message) : PipelineProgressEvent;
