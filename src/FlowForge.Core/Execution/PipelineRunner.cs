using System.Diagnostics;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Execution;

public class PipelineRunner
{
    /// <summary>
    /// The user's own temp folder on Windows. Elsewhere the temp folder is shared and nothing can tell who owns
    /// a folder in it, so staged copies go to the user's data folder; null when the user has none.
    /// </summary>
    internal static readonly string? DefaultStagingRoot = OperatingSystem.IsWindows()
        ? Path.Combine(Path.GetTempPath(), "FlowForge", "runs")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } dataFolder
            ? Path.Combine(dataFolder, "FlowForge", "runs")
            : null;

    // A transform step reports its progress at its start, after every this many jobs and at its end.
    private const int StageReportInterval = 25;

    private const string MayBeOneFile = "another file's name differs only in letter case, and the disk does not tell whether they are one file";

    private readonly NodeRegistry _registry;
    private readonly ILogger<PipelineRunner> _logger;
    private readonly int _maxConcurrency;

    /// <summary>Where runs keep staged copies of the files a transform rewrote; null when there is no safe place.</summary>
    private readonly string? _stagingRoot;

    /// <summary>Opens each of the two files a claim compares.</summary>
    internal Func<string, Stream> OpenForComparing { get; init; } = FileComparison.OpenForReading;

    /// <summary>Creates the copy of an input that another delivery overwrites.</summary>
    internal Func<string, Stream> CreateStagedCopy { get; init; } = static path =>
        new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);

    /// <summary>The free bytes on the drive that holds a path, or null when nothing tells.</summary>
    internal Func<string, long?> FreeSpace { get; init; } = StagingSpace.Free;

    public PipelineRunner(NodeRegistry registry, ILogger<PipelineRunner> logger, int maxConcurrency = 0, string? stagingRoot = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(logger);
        _registry = registry;
        _logger = logger;
        _maxConcurrency = maxConcurrency > 0 ? maxConcurrency : Environment.ProcessorCount;
        _stagingRoot = stagingRoot ?? DefaultStagingRoot;
    }

    public async Task<ExecutionResult> RunAsync(
        PipelineGraph graph,
        bool dryRun = false,
        IProgress<PipelineProgressEvent>? progress = null,
        CancellationToken ct = default)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var stopwatch = Stopwatch.StartNew();
        var result = new ExecutionResult { IsDryRun = dryRun };
        using RunContext context = new(dryRun, _stagingRoot, OpenForComparing, _logger);
        bool succeeded = false;

        try
        {
            GraphValidationResult validation = PipelineGraphValidator.Validate(graph, _registry);
            if (!validation.IsValid)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, validation.Refusals.Select(i => i.Message)));
            }

            IReadOnlyList<GraphIssue> unready = NodeConfigCheck.Check(graph, _registry);
            if (unready.Count > 0)
            {
                throw new NodeConfigurationException(string.Join(Environment.NewLine, unready.Select(i => i.Message)));
            }

            (List<(Guid Id, ISourceNode Node)> sources, List<(Guid Id, ITransformNode Node)> transforms, Dictionary<Guid, IOutputNode> outputs) =
                CreateNodes(graph, validation.Order);

            if (!dryRun && _stagingRoot is not null)
            {
                RunContext.SweepStaleRuns(_stagingRoot, _logger);
            }

            context.MovesOriginals = outputs.Values.Any(o => o.MovesOriginals);
            context.Destinations.ReplacedFolders = [.. outputs.Values.Select(o => o.ReplacesFilesIn).OfType<string>().Select(PathGuard.TryResolvePath).OfType<string>()];
            IReadOnlyList<Connection> connections = validation.Connections;
            var router = new JobRouter(connections, context);

            HashSet<Guid> leadsToMove = PipelineGraphValidator.Reach(
                outputs.Where(o => o.Value.MovesOriginals).Select(o => o.Key),
                connections.ToLookup(c => c.ToNode, c => c.FromNode));

            // Reported only once the pipeline is accepted, so a refused one never shows a scan.
            progress?.Report(new PhaseChanged(ExecutionPhase.Enumerating));
            StagingSpace? space = dryRun ? null : new StagingSpace(
                validation.Order,
                connections,
                transforms.Where(t => StagingSpace.IsImageStep(t.Node)).Select(t => t.Id).ToHashSet(),
                outputs.Keys.ToHashSet(),
                context.Destinations.ReplacedFolders);
            result.TotalFiles = await DiscoverJobsAsync(sources, leadsToMove, router, context, space, progress, ct).ConfigureAwait(false);

            progress?.Report(new PhaseChanged(ExecutionPhase.Processing));
            WarnWhenRoomIsShort(space);

            int stage = 0;
            foreach ((Guid id, ITransformNode transform) in transforms)
            {
                stage++;
                await ApplyTransformAsync(id, transform, stage, transforms.Count, router, context, result, progress, ct).ConfigureAwait(false);
            }

            var outputNumbers = graph.Nodes.Where(n => outputs.ContainsKey(n.Id)).Select((n, i) => (n.Id, Number: i)).ToDictionary(o => o.Id, o => o.Number);
            await DispatchOutputJobsAsync(connections, outputs, outputNumbers, router, context, result, progress, ct).ConfigureAwait(false);

            succeeded = true;
        }
        finally
        {
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;

            _logger.LogInformation(
                "Pipeline {Outcome}: {Total} files, {Succeeded} succeeded, {Failed} failed, {Skipped} skipped, {AlreadyThere} of them already there ({Duration}ms)",
                succeeded ? "completed" : "aborted",
                result.TotalFiles, result.Succeeded, result.Failed, result.Skipped, result.AlreadyThere, result.Duration.TotalMilliseconds);

            if (succeeded)
            {
                progress?.Report(new PhaseChanged(ExecutionPhase.Complete));
            }
        }

        return result;
    }

    /// <summary>One node per definition, in topological order: every source, then every transform, then every output.</summary>
    private (List<(Guid Id, ISourceNode Node)> Sources, List<(Guid Id, ITransformNode Node)> Transforms, Dictionary<Guid, IOutputNode> Outputs) CreateNodes(
        PipelineGraph graph,
        IReadOnlyList<Guid> order)
    {
        var definitions = graph.Nodes.ToDictionary(n => n.Id);
        var ordered = order.Select(id => definitions[id]).ToList();

        var sources = ordered
            .Where(d => _registry.GetCategoryForTypeKey(d.TypeKey) == NodeCategory.Source)
            .Select(d => (d.Id, Node: _registry.GetSource(d)))
            .ToList();
        var transforms = ordered
            .Where(d => _registry.GetCategoryForTypeKey(d.TypeKey) == NodeCategory.Transform)
            .Select(d => (d.Id, Node: _registry.GetTransform(d)))
            .ToList();
        var outputs = ordered
            .Where(d => _registry.GetCategoryForTypeKey(d.TypeKey) == NodeCategory.Output)
            .ToDictionary(d => d.Id, d => _registry.GetOutput(d));

        return (sources, transforms, outputs);
    }

    private static async Task<int> DiscoverJobsAsync(
        List<(Guid Id, ISourceNode Node)> sources,
        HashSet<Guid> leadsToMove,
        JobRouter router,
        RunContext context,
        StagingSpace? space,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        int discovered = 0;
        int lastReportedCount = 0;

        foreach ((Guid id, ISourceNode source) in sources)
        {
            await foreach (FileJob job in source.ProduceAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                job.OriginalNumber = discovered++;
                job.ContentPath = job.OriginalPath;
                (string? resolved, long? size) = context.Lineages.AddOriginal(job, moveAhead: leadsToMove.Contains(id));
                space?.Add(id, resolved, size);
                router.Emit(job, id);

                if (discovered == 1 || discovered - lastReportedCount >= 100)
                {
                    lastReportedCount = discovered;
                    progress?.Report(new FilesDiscovered(discovered));
                }
            }
        }

        if (discovered != lastReportedCount)
        {
            progress?.Report(new FilesDiscovered(discovered));
        }

        return discovered;
    }

    /// <summary>
    /// Says so when the staging drive has less room than the files that may be staged take. It never refuses the run and
    /// never ends it: nothing is known for certain, and a drive that does not tell its free space is passed over.
    /// </summary>
    private void WarnWhenRoomIsShort(StagingSpace? space)
    {
        if (space is not { Needed: > 0 } || _stagingRoot is null)
        {
            return;
        }

        try
        {
            if (FreeSpace(_stagingRoot) is { } free && free < space.Needed)
            {
                (string neededText, string freeText) = StagingSpace.Describe(space.Needed, free);
                _logger.LogWarning(
                    "This run may need up to {Needed} for working copies in the staging folder '{Folder}', and its drive has {Free} free. The run goes on; a file that finds no room there fails and is not saved.",
                    neededText, _stagingRoot, freeText);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Free space for {Folder} is not known", _stagingRoot);
        }
    }

    /// <summary>
    /// Hands each job carried on a connection into an output to that output alone, walking those
    /// connections in graph order and each one's jobs in emission order. Every destination is claimed,
    /// one job at a time in that order, before the first delivery starts, so a moved original is checked
    /// against every claim of the run, and a file that is compared still holds what it held when the run started.
    /// </summary>
    private async Task DispatchOutputJobsAsync(
        IReadOnlyList<Connection> connections,
        Dictionary<Guid, IOutputNode> outputs,
        Dictionary<Guid, int> outputNumbers,
        JobRouter router,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        var deliveries = new List<Delivery>();
        foreach (Connection connection in connections.Where(c => outputs.ContainsKey(c.ToNode)))
        {
            IOutputNode output = outputs[connection.ToNode];
            foreach (FileJob job in router.CarriedOn(connection))
            {
                ct.ThrowIfCancellationRequested();
                job.OutputNumber = outputNumbers[connection.ToNode];
                if (await ClaimDeliveryAsync(job, output, context, result, progress, ct).ConfigureAwait(false) is { } delivery)
                {
                    deliveries.Add(delivery);
                }
            }
        }

        List<(FileJob Job, BranchEnd End)> awaiting = context.AwaitingClaims ?? [];
        context.AwaitingClaims = null;
        foreach ((FileJob job, BranchEnd end) in awaiting)
        {
            RecordEnd(job, end, result, progress);
        }

        deliveries = await CopyAsideReplacedInputsAsync(deliveries, context, result, progress, ct).ConfigureAwait(false);

        var semaphore = new SemaphoreSlim(_maxConcurrency);
        var outputTasks = new List<Task>();

        try
        {
            foreach (Delivery delivery in deliveries)
            {
                await semaphore.WaitAsync(ct).ConfigureAwait(false);
                outputTasks.Add(ConsumeJobAsync(delivery.Job, delivery.Output, delivery.Claim, context, result, progress, semaphore, ct));
            }

            await Task.WhenAll(outputTasks).ConfigureAwait(false);
        }
        catch
        {
            // Drain all in-flight tasks before disposing the semaphore
            // so that Release() calls in ConsumeJobAsync don't hit a disposed object
            if (outputTasks.Count > 0)
            {
                try
                {
                    await Task.WhenAll(outputTasks).ConfigureAwait(false);
                }
                catch
                {
                    // tasks handle their own errors via per-job exception handling
                }
            }

            throw;
        }
        finally
        {
            // Safe to dispose: all tasks are awaited in both normal and error paths above
            semaphore.Dispose();
        }
    }

    /// <summary>
    /// Before the first delivery, copies every input that a claim of another job overwrites (its destination
    /// or backup path) into the run's staging folder and points the input's readers at the copy, so every
    /// delivery reads the bytes its input had when the run started. A dry run makes the same decision and only
    /// logs it. When the copy fails, the job whose claim would overwrite the input fails instead, and the input
    /// stays untouched. Returns the deliveries still to make.
    /// </summary>
    private async Task<List<Delivery>> CopyAsideReplacedInputsAsync(
        List<Delivery> deliveries,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        if (!deliveries.Exists(d => d.Claim?.Kind is ClaimKind.Replace or ClaimKind.ReplaceWithBackup))
        {
            return deliveries;
        }

        (Dictionary<string, List<FileJob>> readers, List<FileJob> unresolved) = IndexReaders(deliveries);
        var handled = new HashSet<FileJob>();
        var refused = new HashSet<FileJob>();
        foreach (Delivery delivery in deliveries)
        {
            if (delivery.Claim is not { Kind: ClaimKind.Replace or ClaimKind.ReplaceWithBackup } claim)
            {
                continue;
            }

            bool Eligible(FileJob reader) => reader != delivery.Job && !handled.Contains(reader) && !refused.Contains(reader);
            string[] targets = claim.BackupPath is null ? [claim.Path] : [claim.Path, claim.BackupPath];
            foreach (string target in targets)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var affected = ReadersOf(target, readers, unresolved, Eligible).ToList();
                    await CopyAsideAsync(affected, handled, context, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    FailOutput(delivery.Job, delivery.Output, new IOException(
                        StagingSpace.IsFull(ex)
                            ? $"{StagingSpace.FullMessage(_stagingRoot)} The folder was to keep a copy of '{target}', which this run still reads and '{delivery.Job.OriginalPath}' would overwrite."
                            : $"'{target}' is an input this run still reads, and it could not be copied aside before '{delivery.Job.OriginalPath}' overwrites it: {ex.Message}",
                        ex));
                    RecordTerminal(delivery.Job, context, result, progress);
                    refused.Add(delivery.Job);
                    break;
                }
            }
        }

        return deliveries.FindAll(d => !refused.Contains(d.Job));
    }

    /// <summary>
    /// Every delivery's content, resolved through links once and keyed ignoring case. A path that cannot be
    /// resolved may be any file, so its reader counts as reading every file a claim overwrites.
    /// </summary>
    private static (Dictionary<string, List<FileJob>> Readers, List<FileJob> Unresolved) IndexReaders(List<Delivery> deliveries)
    {
        var readers = new Dictionary<string, List<FileJob>>(StringComparer.OrdinalIgnoreCase);
        var unresolved = new List<FileJob>();
        foreach (Delivery delivery in deliveries)
        {
            string resolved;
            try
            {
                resolved = PathGuard.ResolvePath(delivery.Job.ContentPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unresolved.Add(delivery.Job);
                continue;
            }

            if (!readers.TryGetValue(resolved, out List<FileJob>? list))
            {
                list = [];
                readers[resolved] = list;
            }

            list.Add(delivery.Job);
        }

        return (readers, unresolved);
    }

    /// <summary>The eligible jobs that may read <paramref name="target"/>: one lookup, then a same-file check only on a hit.</summary>
    private static IEnumerable<FileJob> ReadersOf(
        string target,
        Dictionary<string, List<FileJob>> readers,
        List<FileJob> unresolved,
        Func<FileJob, bool> eligible)
    {
        IEnumerable<FileJob> named = readers.TryGetValue(PathGuard.ResolvePath(target), out List<FileJob>? list)
            ? list.Where(reader => eligible(reader) && PathGuard.MayBeSameFile(reader.ContentPath, target))
            : [];
        return named.Concat(unresolved.Where(eligible));
    }

    /// <summary>Points each reader at a staged copy of the file it reads, one copy per file; a dry run only logs it.</summary>
    private async Task CopyAsideAsync(List<FileJob> affected, HashSet<FileJob> handled, RunContext context, CancellationToken ct)
    {
        foreach (IGrouping<string, FileJob> file in affected.GroupBy(reader => reader.ContentPath, StringComparer.Ordinal))
        {
            if (context.DryRun)
            {
                foreach (FileJob reader in file)
                {
                    reader.NodeLog.Add($"Would copy '{file.Key}' aside first: another delivery of this run overwrites it [dry-run]");
                }
            }
            else
            {
                string copy = await CopyToStagingAsync(file.Key, context, ct).ConfigureAwait(false);
                foreach (FileJob reader in file)
                {
                    context.SetContent(reader, copy);
                }
            }

            handled.UnionWith(file);
        }
    }

    /// <summary>Copies a file into the run's staging folder, keeping its creation and last-write times.</summary>
    private async Task<string> CopyToStagingAsync(string path, RunContext context, CancellationToken ct)
    {
        string staged = context.NewStagingPath(Path.GetExtension(path));
        try
        {
            FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using (source.ConfigureAwait(false))
            {
                Stream copy = CreateStagedCopy(staged);
                await using (copy.ConfigureAwait(false))
                {
                    await source.CopyToAsync(copy, ct).ConfigureAwait(false);
                }
            }

            var info = new FileInfo(path);
            File.SetCreationTimeUtc(staged, info.CreationTimeUtc);
            File.SetLastWriteTimeUtc(staged, info.LastWriteTimeUtc);
            return staged;
        }
        catch
        {
            context.DiscardStaged(staged);
            throw;
        }
    }

    private async Task ApplyTransformAsync(
        Guid nodeId,
        ITransformNode transform,
        int stage,
        int stageCount,
        JobRouter router,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        var given = new HashSet<Guid>();
        IReadOnlyList<FileJob> inputs = router.InputOf(nodeId);
        int done = 0;
        void ReportStage() => progress?.Report(new StageProgress(transform.TypeKey, stage, stageCount, done, inputs.Count));

        foreach (FileJob job in inputs)
        {
            ct.ThrowIfCancellationRequested();
            if (done % StageReportInterval == 0)
            {
                ReportStage();
            }

            done++;
            List<FileJob> transformedList;
            try
            {
                job.Status = FileJobStatus.Processing;
                IEnumerable<FileJob> transformed = await transform.TransformAsync(job, context, ct).ConfigureAwait(false);
                transformedList = transformed.ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                job.Status = FileJobStatus.Failed;

                // Steps write nowhere but into the staging folder.
                job.ErrorMessage = StagingSpace.IsFull(ex) ? StagingSpace.FullMessage(_stagingRoot) : ex.Message;
                _logger.LogError(ex, "Transform {NodeType} failed for {File}", transform.TypeKey, job.OriginalPath);
                context.LeaveOutUntakenBranches();
                EndBeforeOutput(job, context, result, progress);
                continue;
            }

            SettleReturnedJobs(transform.TypeKey, nodeId, job, transformedList, context);
            if (transformedList.Count == 0)
            {
                // Buffered nodes intentionally return empty from TransformAsync;
                // their jobs are routed after FlushAsync.
                if (transform is IBufferedTransformNode)
                {
                    given.Add(job.Id);
                }
                else
                {
                    HandleEmptyTransformResult(transform, job, context, result, progress);
                }
            }
            else
            {
                RouteEmitted(transform.TypeKey, nodeId, transformedList, router, context, result, progress);
            }
        }

        if (transform is IBufferedTransformNode buffered)
        {
            var flushed = (await buffered.FlushAsync(context, ct).ConfigureAwait(false)).ToList();
            EnsureFlushReturnsWhatItWasGiven(transform.TypeKey, nodeId, given, flushed);
            context.LeaveOutUntakenBranches();
            RouteEmitted(transform.TypeKey, nodeId, flushed, router, context, result, progress);
        }

        ReportStage();
    }

    /// <summary>
    /// The count of open branches knows only the jobs a buffered node was given, so its flush must return exactly
    /// those, each once. Anything else stops the run before any of them is delivered.
    /// </summary>
    private static void EnsureFlushReturnsWhatItWasGiven(string typeKey, Guid nodeId, IReadOnlySet<Guid> given, IReadOnlyList<FileJob> flushed)
    {
        var returned = new HashSet<Guid>();
        int foreign = 0;
        foreach (FileJob job in flushed)
        {
            if (!given.Contains(job.Id) || !returned.Add(job.Id))
            {
                foreign++;
            }
        }

        int missing = given.Count - returned.Count;
        if (foreign > 0 || missing > 0)
        {
            throw new InvalidOperationException(
                $"Transform '{typeKey}' ({nodeId}) must return exactly the files it was given when it flushes; it left out {missing} and returned {foreign} it was not given.");
        }
    }

    /// <summary>
    /// Brings the count of open branches in line with what a transform returned for one job. The count and the
    /// content count know an extra job only when <see cref="RunContext.Branch"/> made it from that job, so every job
    /// returned after the first must be such a branch, each once; anything else stops the run before any file is
    /// delivered. A branch it made and did not return, and the job itself when a branch came back in its place, end
    /// here undelivered, which keeps the original.
    /// </summary>
    private void SettleReturnedJobs(string typeKey, Guid nodeId, FileJob given, IReadOnlyList<FileJob> transformed, RunContext context)
    {
        int foreign = transformed.Skip(1).Count(extra => !context.TakeBranch(extra, given));
        if (foreign > 0)
        {
            throw new InvalidOperationException(
                $"Transform '{typeKey}' ({nodeId}) must make every extra file it returns with RunContext.Branch; it returned {foreign} made some other way.");
        }

        int leftOut = 0;
        if (transformed.Count > 0 && transformed[0].Id != given.Id)
        {
            if (context.TakeBranch(transformed[0], given))
            {
                context.Lineages.LeaveOut(given);
                leftOut++;
            }
            else
            {
                context.Lineages.Replace(given, transformed[0]);
            }
        }

        leftOut += context.LeaveOutUntakenBranches();
        if (leftOut > 0)
        {
            _logger.LogWarning(
                "Transform {NodeType} left {Count} files made from {File} out of what it returned; a move will keep the original",
                typeKey, leftOut, given.OriginalPath);
        }
    }

    private void HandleEmptyTransformResult(
        ITransformNode transform,
        FileJob job,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress)
    {
        if (job.Status == FileJobStatus.Failed)
        {
            _logger.LogError("Transform {NodeType} set Failed for {File}: {ErrorMessage}", transform.TypeKey, job.OriginalPath, job.ErrorMessage);
        }
        else if (job.Status != FileJobStatus.Skipped)
        {
            job.Status = FileJobStatus.Skipped;
            job.NodeLog.Add($"Transform '{transform.TypeKey}' returned empty with no status change — treated as skipped.");
            _logger.LogWarning(
                "Transform {NodeType} returned empty for {File} with status Processing — treating as skipped",
                transform.TypeKey, job.OriginalPath);
        }

        EndBeforeOutput(job, context, result, progress);
    }

    /// <summary>A failed or skipped job ends at the node that emitted it; every other job travels on.</summary>
    private void RouteEmitted(
        string typeKey,
        Guid nodeId,
        IEnumerable<FileJob> emitted,
        JobRouter router,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress)
    {
        foreach (FileJob job in emitted)
        {
            if (job.Status == FileJobStatus.Failed)
            {
                _logger.LogError("Transform {NodeType} set Failed for {File}: {ErrorMessage}", typeKey, job.OriginalPath, job.ErrorMessage);
                EndBeforeOutput(job, context, result, progress);
            }
            else if (job.Status == FileJobStatus.Skipped)
            {
                EndBeforeOutput(job, context, result, progress);
            }
            else
            {
                router.Emit(job, nodeId);
            }
        }
    }

    /// <summary>
    /// Ends a job no output gets to see. When its preview is unresolved, the real run may let it pass after all, take
    /// any name with it and move the original.
    /// </summary>
    private void EndBeforeOutput(FileJob job, RunContext context, ExecutionResult result, IProgress<PipelineProgressEvent>? progress)
    {
        if (job.PreviewMarker == PreviewMarker.Unresolved)
        {
            context.Destinations.MayMissJobs = true;
            context.Lineages.RecordMove(job);
        }

        RecordTerminal(job, context, result, progress);
    }

    /// <summary>
    /// Claims the job's destination. Null when that ended the job: a refusal fails it, and a file that is already
    /// there skips it, which is on record before the first original can be deleted.
    /// </summary>
    private async Task<Delivery?> ClaimDeliveryAsync(
        FileJob job,
        IOutputNode output,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        // Before the claim, since a dry run also says why an original stays when the claim is refused.
        if (context.DryRun && output.MovesOriginals)
        {
            context.Lineages.RecordMove(job);
        }

        try
        {
            DestinationClaim? claim = await output.ClaimDestinationAsync(job, context, ct).ConfigureAwait(false);
            job.DestinationPath = claim?.Path;
            if (context.DryRun)
            {
                // Already set where the claim may end on another name and replace the file there.
                job.PreviewClaim ??= claim?.Kind;
            }

            if (claim is not { Kind: ClaimKind.AlreadyThere })
            {
                return new Delivery(job, output, claim);
            }

            job.CurrentPath = claim.Path;
            job.AlreadyThere = true;
            job.Status = FileJobStatus.Skipped;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An answer, not a breakdown: the file's own error line says it, and the log keeps the details.
            RecordOutputFailure(job, output, ex);
            _logger.LogInformation(ex, "Output node {Node} refused {File}", output.TypeKey, job.FileName);
        }

        RecordTerminal(job, context, result, progress);
        return null;
    }

    private async Task ConsumeJobAsync(
        FileJob job,
        IOutputNode output,
        DestinationClaim? claim,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        SemaphoreSlim semaphore,
        CancellationToken ct)
    {
        try
        {
            try
            {
                await output.ConsumeAsync(job, claim, context, ct).ConfigureAwait(false);
                job.Status = FileJobStatus.Succeeded;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                FailOutput(job, output, ex);
            }

            RecordTerminal(job, context, result, progress);
        }
        finally
        {
            semaphore.Release();
        }
    }

    private void FailOutput(FileJob job, IOutputNode output, Exception ex)
    {
        RecordOutputFailure(job, output, ex);
        _logger.LogError(ex, "Output node {Node} failed for {File}", output.TypeKey, job.FileName);
    }

    private static void RecordOutputFailure(FileJob job, IOutputNode output, Exception ex)
    {
        job.Status = FileJobStatus.Failed;
        string reason = $"Output '{output.TypeKey}' failed: {ex.Message}";
        job.NodeLog.Add(reason);
        job.ErrorMessage ??= reason;
    }

    /// <summary>
    /// Records one terminal job: exactly one counter, one <see cref="ExecutionResult.Jobs"/> entry and one
    /// <see cref="FileProcessed"/>, which completes the original when this was its last live branch.
    /// The job's staged content is let go, and a moved original is deleted once every delivery of it is in place.
    /// A dry run holds the record back while a later claim may still change what it says about the original.
    /// </summary>
    private void RecordTerminal(
        FileJob job,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress)
    {
        context.ReleaseContent(job);
        BranchEnd end = context.Lineages.Complete(job);
        if (end.Forecast is not null && context.AwaitingClaims is { } awaiting)
        {
            awaiting.Add((job, end));
            return;
        }

        RecordEnd(job, end, result, progress);
    }

    private void RecordEnd(FileJob job, BranchEnd end, ExecutionResult result, IProgress<PipelineProgressEvent>? progress)
    {
        foreach (string original in end.MovedOriginals)
        {
            switch (end.Keep)
            {
                case KeepReason.None:
                    DeleteMovedOriginal(job, original);
                    break;
                case KeepReason.Changed:
                    KeepMovedOriginal(job, original, "it changed during the run");
                    break;
                case KeepReason.AlreadyThere:
                    _logger.LogInformation("Move: kept original {Path}: one of its results was already there", original);
                    job.NodeLog.Add($"Move: kept original '{Path.GetFileName(original)}': one of its results was already there");
                    break;
                case KeepReason.MayBeAnotherFile:
                    _logger.LogWarning("Move: kept original {Path}: another file's name differs from it only in letter case, and they may be one file", original);
                    job.NodeLog.Add($"Move: kept original '{Path.GetFileName(original)}': {MayBeOneFile}");
                    break;
                default:
                    throw new UnreachableException($"No rule for {end.Keep}.");
            }
        }

        OriginalForecast? forecast = end.Forecast?.Invoke();
        if (forecast is not null)
        {
            foreach (string line in Describe(forecast))
            {
                job.NodeLog.Add(line);
            }
        }

        lock (result)
        {
            CountForecast(forecast, result);
            switch (job.Status)
            {
                case FileJobStatus.Succeeded:
                    result.Succeeded++;
                    break;
                case FileJobStatus.Failed:
                    result.Failed++;
                    break;
                case FileJobStatus.Skipped:
                    result.Skipped++;
                    result.AlreadyThere += job.AlreadyThere ? 1 : 0;
                    break;
                default:
                    throw new UnreachableException($"A terminal job cannot have status {job.Status}.");
            }

            result.Jobs.Add(job);
        }

        progress?.Report(new FileProcessed(job) { CompletesOriginal = end.CompletesDiscovery });
    }

    /// <summary>What a dry run says about an original, one line for each file it is.</summary>
    private static IEnumerable<string> Describe(OriginalForecast forecast)
    {
        string? kept = forecast.Keep switch
        {
            KeepReason.None => null,
            KeepReason.MayBeAnotherFile => MayBeOneFile,
            KeepReason.Failed => "one of its results fails",
            KeepReason.AlreadyThere => "one of its results is already there",
            KeepReason.NotReplaced => "a file with the name of one of its results is already there and is not replaced",
            KeepReason.Claimed => "this run saves a file under its name",
            KeepReason.LeadsElsewhere => "its path runs through a link that leads elsewhere or cannot be followed",
            KeepReason.LeftOut => "a step did not pass on one of its results",
            KeepReason.NotMoved => "none of its results reaches an output set to move",
            _ => throw new UnreachableException($"No dry run foresees {forecast.Keep}."),
        };
        string? open = (kept, forecast.Undecided, forecast.Replacement) switch
        {
            (not null, _, Replacement.Possible) => "replaced or kept",
            (null, true, Replacement.Possible) => "deleted, replaced or kept",
            (null, true, Replacement.None) => "deleted or kept",
            _ => null,
        };
        return forecast.Originals.Select(Path.GetFileName).Select(name => forecast.Replacement == Replacement.Certain
            ? $"Move: would replace original '{name}': this run saves a file with other content under its name [dry-run]"
            : open is not null ? $"Move: original '{name}' may be {open}: that depends on files a dry run does not open [dry-run]"
            : kept is not null ? $"Move: would keep original '{name}': {kept} [dry-run]"
            : $"Move: would delete original '{name}' once every copy of it is in place, unless it changes before then or another program is still writing to it [dry-run]");
    }

    private static void CountForecast(OriginalForecast? forecast, ExecutionResult result)
    {
        if (forecast is { Undecided: true })
        {
            result.OriginalsUndecided += forecast.Originals.Count;
        }
        else if (forecast is { Keep: KeepReason.None })
        {
            result.OriginalsToDelete += forecast.Originals.Count;
        }
    }

    /// <summary>The delivery may hold only part of the file, so the original stays; the delivery still counts as succeeded.</summary>
    private void KeepMovedOriginal(FileJob job, string original, string reason)
    {
        _logger.LogWarning("Move: kept original {Path}: {Reason}, so the delivery may be incomplete", original, reason);
        job.NodeLog.Add($"Move: kept original '{Path.GetFileName(original)}': {reason}");
    }

    /// <summary>A failed delete keeps the original; the delivery still counts as succeeded.</summary>
    private void DeleteMovedOriginal(FileJob job, string original)
    {
        try
        {
            if (OpenWriterProbe.IsOpenForWriting(original))
            {
                KeepMovedOriginal(job, original, "another program still has it open for writing");
                return;
            }

            File.Delete(original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Move: could not delete original {Path}", original);
            job.NodeLog.Add($"Move: could not delete original '{Path.GetFileName(original)}': {ex.Message}");
        }
    }

    /// <summary>One claimed job waiting for its output to deliver it.</summary>
    private sealed record Delivery(FileJob Job, IOutputNode Output, DestinationClaim? Claim);
}
