using FlowForge.Core.Execution;

namespace FlowForge.CLI;

/// <summary>The CLI's process exit codes.</summary>
internal static class CliExitCode
{
    /// <summary>Every file succeeded, was already there or was skipped, or there were no files.</summary>
    internal const int Success = 0;

    /// <summary>Some files succeeded or were already there, and some failed.</summary>
    internal const int Partial = 1;

    /// <summary>Every processed file failed, or the run did not finish or never started (invalid arguments, a load or configuration error, cancellation, an unexpected error).</summary>
    internal const int Failure = 2;

    /// <summary>Maps a completed run to its exit code. A file that was already there counts as a success; any other skipped file counts toward neither.</summary>
    internal static int FromResult(ExecutionResult result)
    {
        if (result.Failed == 0)
        {
            return Success;
        }

        return result.Succeeded + result.AlreadyThere > 0 ? Partial : Failure;
    }
}
