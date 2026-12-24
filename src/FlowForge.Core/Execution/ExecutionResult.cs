using FlowForge.Core.Models;

namespace FlowForge.Core.Execution;

public class ExecutionResult
{
    public bool IsDryRun { get; init; }
    public int TotalFiles { get; set; }
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }

    /// <summary>
    /// How many of the <see cref="Skipped"/> files were skipped because the destination already held the same bytes;
    /// the others were dropped on the way, by a filter for example.
    /// </summary>
    public int AlreadyThere { get; set; }

    /// <summary>
    /// Dry run only, 0 otherwise: how many originals the real run deletes once every copy of them is in place, unless one
    /// changes before then or another program is still writing to it.
    /// </summary>
    public int OriginalsToDelete { get; set; }

    /// <summary>
    /// Dry run only, 0 otherwise: how many originals the real run may delete or keep, depending on files a dry run does
    /// not open. None of them is counted in <see cref="OriginalsToDelete"/>.
    /// </summary>
    public int OriginalsUndecided { get; set; }

    /// <summary>
    /// How many originals should have been named after the date they were taken and have none, or none that can be read.
    /// A dry run counts them only when it reads the dates.
    /// </summary>
    public int WithoutDateTaken { get; set; }

    /// <summary>
    /// Dry run only: true when names use the date of the file for now, because the dry run did not open the photos for the
    /// date they were taken. One that reads the dates shows the real names.
    /// </summary>
    public bool DatesNotRead { get; set; }

    public TimeSpan Duration { get; set; }

    /// <summary>
    /// All processed jobs. Thread-safety contract: during pipeline execution,
    /// <see cref="PipelineRunner"/> holds <c>lock (result)</c> on the <see cref="ExecutionResult"/>
    /// instance when mutating this list and the counter properties. All reads happen after
    /// execution completes, so no concurrent read/write conflicts occur.
    /// <para/>
    /// Note: this list grows with every file in the pipeline and is unbounded.
    /// For very large pipelines (100k+ files), callers should consider streaming
    /// results via <see cref="PipelineProgressEvent"/> rather than inspecting this list.
    /// </summary>
    public IList<FileJob> Jobs { get; init; } = new List<FileJob>();
}
