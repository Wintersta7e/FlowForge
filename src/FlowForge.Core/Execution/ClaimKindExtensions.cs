namespace FlowForge.Core.Execution;

/// <summary>Questions asked about a <see cref="ClaimKind"/> in more than one place.</summary>
public static class ClaimKindExtensions
{
    /// <summary>Whether a dry run left open what happens at the destination: only the real run compares files.</summary>
    public static bool IsComparedAtRun(this ClaimKind kind) =>
        kind is ClaimKind.ComparedAtRun or ClaimKind.MayReplace or ClaimKind.MayReplaceWithBackup;
}
