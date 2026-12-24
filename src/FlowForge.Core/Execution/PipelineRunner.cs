using System.Diagnostics;
using FlowForge.Core.Imaging;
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

    /// <summary>Opens a photo for the date it was taken.</summary>
    internal Func<string, Stream> OpenForDates { get; init; } = PhotoDate.Open;

    /// <summary>Gives an input a second name before a file it trades names with takes its place; false when the disk cannot.</summary>
    internal Func<string, string, bool> LinkOriginal { get; init; } = HardLink.TryCreate;

    /// <summary>Creates the copy of an input that is kept where it cannot have a second name.</summary>
    internal Func<string, Stream> CreateKeptCopy { get; init; } = static path =>
        new FileStream(path, AccessRights.NewFile(getsRights: true));

    /// <summary>Waits until the names in a folder are on disk. A test puts its own in place to see when that happens.</summary>
    internal Action<string> SyncFolder { get; init; } = FolderSync.ToDisk;

    /// <summary>Tells what the disk calls a folder. A test puts its own in place.</summary>
    internal Func<string, FolderIdentity?> IdentifyFolder { get; init; } = FolderIdentity.Of;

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

    public Task<ExecutionResult> RunAsync(
        PipelineGraph graph,
        bool dryRun = false,
        IProgress<PipelineProgressEvent>? progress = null,
        CancellationToken ct = default) => RunAsync(graph, dryRun, readDates: false, progress, ct);

    /// <param name="graph">The pipeline.</param>
    /// <param name="dryRun">True to write, move and delete nothing.</param>
    /// <param name="readDates">
    /// True to let a dry run open the photos for the date they were taken, and for nothing else, where a name needs it. A
    /// real run always reads it.
    /// </param>
    /// <param name="progress">Hears what the run does.</param>
    /// <param name="ct">Stops the run.</param>
    public async Task<ExecutionResult> RunAsync(
        PipelineGraph graph,
        bool dryRun,
        bool readDates,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var stopwatch = Stopwatch.StartNew();
        var result = new ExecutionResult { IsDryRun = dryRun };
        using RunContext context = new(dryRun, _stagingRoot, OpenForComparing, _logger, new FolderMap(IdentifyFolder)) { SyncFolder = SyncFolder, OpenForDates = OpenForDates, ReadDates = readDates };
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

            context.OriginalsMayGo = outputs.Values.Any(o => o.MovesOriginals);
            context.Destinations.ReplacedFolders = [.. outputs.Values.Select(o => o.ReplacesFilesIn).OfType<string>().Where(folder => context.Destinations.Folders.TryResolve(folder) is not null)];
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
                outputs.Keys.ToHashSet());
            result.TotalFiles = await DiscoverJobsAsync(sources, [.. outputs.Values.Select(o => o.SavesIn).OfType<string>()], leadsToMove, router, context, space, progress, ct).ConfigureAwait(false);

            progress?.Report(new PhaseChanged(ExecutionPhase.Processing));
            WarnWhenRoomIsShort(space, progress);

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
            (result.WithoutDateTaken, result.DatesNotRead) = (context.WithoutDateTaken, context.DatesNotRead);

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

    private async Task<int> DiscoverJobsAsync(
        List<(Guid Id, ISourceNode Node)> sources,
        IReadOnlyList<string> outputFolders,
        HashSet<Guid> leadsToMove,
        JobRouter router,
        RunContext context,
        StagingSpace? space,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        int discovered = 0;
        int lastReportedCount = 0;
        int leftOut = 0;

        foreach ((Guid id, ISourceNode source) in sources)
        {
            List<string> resultFolders = ResultFoldersBelow(source.ReadsTreeOf, outputFolders, context.Destinations.Folders);
            await foreach (FileJob job in source.ProduceAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                if (resultFolders.Exists(folder => IsResult(job.OriginalPath, folder, context.Destinations.Folders)))
                {
                    leftOut++;
                    continue;
                }

                job.OriginalNumber = discovered++;
                job.ContentPath = job.OriginalPath;
                long? size = context.Lineages.AddOriginal(job, moveAhead: leadsToMove.Contains(id));
                space?.Add(id, size);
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

        if (leftOut > 0)
        {
            var note = new FilesLeftOut(leftOut);
            progress?.Report(note);
            _logger.LogInformation("{Message}", note.Message);
        }

        return discovered;
    }

    /// <summary>
    /// The output folders that lie below a folder read with all its subfolders. What is in them came out of this pipeline
    /// or was there for other reasons, and is no input either way.
    /// </summary>
    private static List<string> ResultFoldersBelow(string? readFolder, IReadOnlyList<string> outputFolders, FolderMap folders)
    {
        if (readFolder is null)
        {
            return [];
        }

        // A folder whose links cannot be followed refuses its deliveries itself, and no file is read through a link.
        return [.. outputFolders.Where(folder => Directory.Exists(folder) && folders.TryResolve(folder) is not null
            && folders.TryResolve(readFolder) is not null && FolderPatternCheck.IsBelow(folder, readFolder, folders))];
    }

    /// <summary>
    /// Whether the file is in <paramref name="resultFolder"/>. The file itself must be there too, not only its folder: on a
    /// drive that passes for another one it is an original, and leaving it out would go unnoticed.
    /// </summary>
    private static bool IsResult(string path, string resultFolder, FolderMap folders) =>
        folders.PathWithin(path, resultFolder) is { } there && PathGuard.IsSameFile(path, there);

    /// <summary>
    /// Says so when the staging drive has less room than the files that may be staged take. It never refuses the run and
    /// never ends it: nothing is known for certain, and a drive that does not tell its free space is passed over.
    /// </summary>
    private void WarnWhenRoomIsShort(StagingSpace? space, IProgress<PipelineProgressEvent>? progress)
    {
        if (space is not { Needed: > 0 } || _stagingRoot is null)
        {
            return;
        }

        long? free;
        try
        {
            free = FreeSpace(_stagingRoot);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Free space for {Folder} is not known", _stagingRoot);
            return;
        }

        if (free < space.Needed)
        {
            string message = StagingSpace.ShortMessage(space.Needed, free.Value, _stagingRoot);
            progress?.Report(new StagingRoomShort(message));
            _logger.LogWarning("{Message}", message);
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
        var claimed = new List<Delivery>();
        foreach (Connection connection in connections.Where(c => outputs.ContainsKey(c.ToNode)))
        {
            IOutputNode output = outputs[connection.ToNode];
            foreach (FileJob job in router.CarriedOn(connection))
            {
                ct.ThrowIfCancellationRequested();
                job.OutputNumber = outputNumbers[connection.ToNode];
                if (await ClaimDeliveryAsync(job, output, context, result, progress, ct).ConfigureAwait(false) is { } delivery)
                {
                    claimed.Add(delivery);
                }
            }
        }

        // Every file a filter dropped or a step failed on is known by now, and nothing is delivered yet.
        var replacements = new InputReplacements(claimed, context.Lineages);
        replacements.Settle(delivery => RefuseReplacement(delivery, context, result, progress));
        context.OriginalsMayGo |= replacements.Any;

        List<(FileJob Job, BranchEnd End)> awaiting = context.AwaitingClaims ?? [];
        context.AwaitingClaims = null;
        foreach ((FileJob job, BranchEnd end) in awaiting)
        {
            RecordEnd(job, end, result, progress);
        }

        await DeliverAsync(replacements, context, result, progress, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes the deliveries, several at once. One that takes the place of an input starts only after every other delivery
    /// of that input: the input is then read no more, and if one of them failed it stays.
    /// </summary>
    private async Task DeliverAsync(
        InputReplacements replacements,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        var ready = new Queue<DeliveryStep>(replacements.Start());
        var active = new List<Task<DeliveryStep>>();
        try
        {
            while (ready.Count > 0 || active.Count > 0)
            {
                while (ready.Count > 0 && active.Count < _maxConcurrency)
                {
                    ct.ThrowIfCancellationRequested();
                    DeliveryStep step = ready.Dequeue();
                    active.Add(DeliverStepAsync(step, replacements, context, result, progress, ct));
                }

                Task<DeliveryStep> ended = await Task.WhenAny(active).ConfigureAwait(false);
                active.Remove(ended);
                foreach (DeliveryStep next in replacements.Finish(await ended.ConfigureAwait(false)))
                {
                    ready.Enqueue(next);
                }
            }

            if (replacements.Unfinished > 0)
            {
                throw new UnreachableException($"{replacements.Unfinished} deliveries wait for each other.");
            }
        }
        catch
        {
            // The run folder goes when the run ends, so nothing may still read from it.
            try
            {
                await Task.WhenAll(active).ConfigureAwait(false);
            }
            catch
            {
                // Every task has dealt with its own errors.
            }

            throw;
        }
    }

    /// <summary>Makes the deliveries of one step and returns it.</summary>
    private async Task<DeliveryStep> DeliverStepAsync(
        DeliveryStep step,
        InputReplacements replacements,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        if (step.Deliveries.Any(replacements.MustNotReplace))
        {
            // In a circle the refusal of one refuses the next.
            foreach (Delivery delivery in step.Deliveries)
            {
                RefuseReplacement(delivery, context, result, progress);
            }

            return step;
        }

        if (step.Deliveries.Count > 1)
        {
            if (!context.DryRun)
            {
                await DeliverCircleAsync(step, replacements, context, result, progress, ct).ConfigureAwait(false);
                return step;
            }

            bool certain = !step.Deliveries.Any(d => d.Job.PreviewClaim?.IsComparedAtRun() == true);
            foreach (Delivery delivery in certain ? step.Deliveries : [])
            {
                delivery.Job.NodeLog.Add($"Would keep '{replacements.ReplacerOf(delivery, step).Claim!.Path}' under a second name first: files of this run trade names [dry-run]");
            }
        }

        foreach (Delivery delivery in step.Deliveries)
        {
            await ConsumeJobAsync(delivery.Job, delivery.Output, delivery.Claim, context, result, progress, ct).ConfigureAwait(false);
        }

        return step;
    }

    /// <summary>
    /// Saves files that trade names, all of them or none. Each input is first kept under a second name in its own folder:
    /// a copy elsewhere would be lost when the run is killed, and putting it back could find the disk full. When one
    /// file cannot be saved, or the run is cancelled, every input gets its name back.
    /// </summary>
    private async Task DeliverCircleAsync(
        DeliveryStep step,
        InputReplacements replacements,
        RunContext context,
        ExecutionResult result,
        IProgress<PipelineProgressEvent>? progress,
        CancellationToken ct)
    {
        // By the delivery that brings the input.
        var kept = new Dictionary<FileJob, (string Path, string Copy)>();
        var names = step.Deliveries.ToDictionary(d => d.Job, d => d.Job.CurrentPath);

        // Each name a delivery was sent to, with what it put there; null until it has.
        var installed = new Dictionary<string, LineageCounter.FileStamp?>(StringComparer.Ordinal);
        Delivery current = step.Deliveries[0];
        try
        {
            foreach (Delivery delivery in step.Deliveries)
            {
                current = delivery;
                context.Lineages.RefuseChanged(delivery.Claim!.Path);
            }

            foreach (Delivery delivery in step.Deliveries)
            {
                current = delivery;
                string path = replacements.ReplacerOf(delivery, step).Claim!.Path;
                string copy = await KeepOriginalAsync(path, ct).ConfigureAwait(false);
                kept.Add(delivery.Job, (path, copy));
                if (PathGuard.MayBeSameFile(delivery.Job.ContentPath, path))
                {
                    context.SetContent(delivery.Job, copy);
                }
            }

            foreach (string folder in kept.Values.Select(k => Path.GetDirectoryName(Path.GetFullPath(k.Copy))!).Distinct(StringComparer.Ordinal))
            {
                context.SyncFolder(folder);
            }

            foreach (Delivery delivery in step.Deliveries)
            {
                current = delivery;
                string path = delivery.Claim!.Path;
                installed[path] = null;
                await delivery.Output.ConsumeAsync(delivery.Job, delivery.Claim, context, ct).ConfigureAwait(false);
                installed[path] = LineageCounter.TryStamp(path);
            }
        }
        catch (Exception ex)
        {
            Dictionary<FileJob, string> notPutBack = await PutBackAsync(kept, installed).ConfigureAwait(false);
            if (ex is OperationCanceledException)
            {
                throw;
            }

            foreach (Delivery delivery in step.Deliveries)
            {
                delivery.Job.CurrentPath = names[delivery.Job];
                string reason = delivery == current
                    ? ex.Message
                    : $"This file trades names with others, and '{Path.GetFileName(current.Job.OriginalPath)}' could not be saved, so every one of them stays as it was.";
                FailOutput(delivery.Job, delivery.Output, new IOException(notPutBack.TryGetValue(delivery.Job, out string? lost) ? $"{reason} {lost}" : reason, ex));
                RecordTerminal(delivery.Job, context, result, progress);
            }

            return;
        }

        foreach ((_, string copy) in kept.Values)
        {
            DeleteKept(copy);
        }

        foreach (Delivery delivery in step.Deliveries)
        {
            delivery.Job.Status = FileJobStatus.Succeeded;
            RecordTerminal(delivery.Job, context, result, progress);
        }
    }

    /// <summary>
    /// Keeps the file at <paramref name="path"/> under a second name beside it and returns that name. Where the disk
    /// gives a file one name only, it is a copy, on disk before this returns.
    /// </summary>
    private async Task<string> KeepOriginalAsync(string path, CancellationToken ct)
    {
        string copy = KeptName.Beside(path);
        try
        {
            if (LinkOriginal(path, copy))
            {
                return copy;
            }

            FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using (source.ConfigureAwait(false))
            {
                Stream target = CreateKeptCopy(copy);
                await using (target.ConfigureAwait(false))
                {
                    var file = target as FileStream;
                    if (file is not null)
                    {
                        AccessRights.Copy(path, file);
                    }

                    await source.CopyToAsync(target, ct).ConfigureAwait(false);
                    await target.FlushAsync(ct).ConfigureAwait(false);
                    if (file is not null)
                    {
                        var info = new FileInfo(path);
                        File.SetCreationTimeUtc(file.SafeFileHandle, info.CreationTimeUtc);
                        File.SetLastWriteTimeUtc(file.SafeFileHandle, info.LastWriteTimeUtc);
                        RandomAccess.FlushToDisk(file.SafeFileHandle);
                    }
                }
            }

            return copy;
        }
        catch (Exception ex)
        {
            DeleteKept(copy);
            if (ex is not (IOException or UnauthorizedAccessException))
            {
                throw;
            }

            throw new IOException(
                StagingSpace.IsFull(ex)
                    ? $"'{path}' trades names with other files, and its drive has no room for the copy the run needs meanwhile. Free some space there and run again."
                    : $"'{path}' trades names with other files, and the copy the run needs meanwhile could not be made: {ex.Message}",
                ex);
        }
    }

    /// <summary>
    /// Gives every kept input its name back where a delivery took it. Returns what to say about those that could not have
    /// it, because something else has the name by now; their bytes stay under the second name.
    /// </summary>
    private async Task<Dictionary<FileJob, string>> PutBackAsync(
        Dictionary<FileJob, (string Path, string Copy)> kept,
        Dictionary<string, LineageCounter.FileStamp?> installed)
    {
        var failed = new Dictionary<FileJob, string>();
        foreach ((FileJob job, (string path, string copy)) in kept)
        {
            try
            {
                if (installed.TryGetValue(path, out LineageCounter.FileStamp? stamp))
                {
                    if (stamp is not null && stamp == LineageCounter.TryStamp(path))
                    {
                        File.Move(copy, path, overwrite: true);
                    }
                    else if (!File.Exists(path))
                    {
                        HardLink.MoveToFreeName(copy, path);
                    }
                    else if (!await FileComparison.HaveSameBytesAsync(copy, path, FileComparison.OpenForReading, CancellationToken.None).ConfigureAwait(false))
                    {
                        // A delivery that failed leaves the file there as it was, so this one came from elsewhere.
                        throw new IOException($"'{path}' is a file this run did not save.");
                    }
                }

                DeleteKept(copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not put '{Path}' back; it is kept as '{Copy}'", path, copy);
                failed[job] = $"It could not get its name back; it is kept as '{copy}'.";
            }
        }

        return failed;
    }

    private void DeleteKept(string copy)
    {
        try
        {
            File.Delete(copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete the second name '{Copy}' of a file that traded names", copy);
        }
    }

    /// <summary>Fails a job whose result would take the place of an input that stays.</summary>
    private void RefuseReplacement(Delivery delivery, RunContext context, ExecutionResult result, IProgress<PipelineProgressEvent>? progress)
    {
        delivery.Job.PreviewClaim = null;
        var refusal = new IOException(InputReplacements.RefusalMessage(delivery.Claim!.Path));
        RecordOutputFailure(delivery.Job, delivery.Output, refusal);
        _logger.LogInformation(refusal, "Output node {Node} refused {File}", delivery.Output.TypeKey, delivery.Job.FileName);
        RecordTerminal(delivery.Job, context, result, progress);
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
        CancellationToken ct)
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
}
