namespace FlowForge.Core.Execution;

/// <summary>What a dry run foresees for one original that a move can reach.</summary>
/// <param name="Originals">Its path, or every spelling of it that is a file of its own.</param>
/// <param name="Keep">Why it stays whatever the real run finds; <see cref="KeepReason.None"/> when nothing known keeps it.</param>
/// <param name="Undecided">True when nothing known keeps it and the real run may still do so, depending on files a dry run does not open.</param>
/// <param name="Replacement">Whether the run saves other content under its name, whatever else is said of it.</param>
internal sealed record OriginalForecast(IReadOnlyList<string> Originals, KeepReason Keep, bool Undecided, Replacement Replacement);
