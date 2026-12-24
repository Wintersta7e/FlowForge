using FlowForge.Core.Models;

namespace FlowForge.Core.Execution;

/// <summary>
/// The deliveries of one run that take the place of one of its inputs. An input whose own results are not all saved
/// stays where it is, so such a delivery is refused when that is known beforehand, and otherwise waits for every other
/// delivery of that input.
/// </summary>
internal sealed class InputReplacements
{
    private readonly LineageCounter _lineages;
    private readonly List<Delivery> _deliveries;
    private readonly Dictionary<FileJob, LineageCounter.Original> _sources = [];
    private readonly Dictionary<FileJob, LineageCounter.Original> _replaced = [];
    private readonly Dictionary<LineageCounter.Original, List<Delivery>> _replacers = [];
    private readonly Dictionary<FileJob, int> _place = [];

    /// <summary>The steps that still wait for deliveries of an input, by that input, and how many each waits for.</summary>
    private readonly Dictionary<LineageCounter.Original, DeliveryStep> _waiting = [];
    private readonly Dictionary<DeliveryStep, int> _open = new(ReferenceEqualityComparer.Instance);

    /// <param name="deliveries">Every claimed delivery of the run, in the order they were claimed.</param>
    /// <param name="lineages">The run's inputs and what became of their results so far.</param>
    public InputReplacements(IEnumerable<Delivery> deliveries, LineageCounter lineages)
    {
        _lineages = lineages;
        _deliveries = [.. deliveries];
        foreach (Delivery delivery in _deliveries)
        {
            _place[delivery.Job] = _place.Count;
            if (lineages.AddDelivery(delivery.Job, delivery.Claim) is { } source)
            {
                _sources[delivery.Job] = source;
            }

            if (delivery.Claim is { } claim && MayReplace(claim.Kind) && lineages.OriginalNamed(claim.Path) is { } replaced)
            {
                _replaced[delivery.Job] = replaced;
                if (!_replacers.TryGetValue(replaced, out List<Delivery>? replacers))
                {
                    replacers = [];
                    _replacers[replaced] = replacers;
                }

                replacers.Add(delivery);
            }
        }
    }

    /// <summary>True when a result takes the place of an input.</summary>
    public bool Any => _replaced.Count > 0;

    /// <summary>The steps that have not finished yet.</summary>
    public int Unfinished => _open.Count;

    /// <summary>The sentence for a file that would have replaced the one at <paramref name="path"/>.</summary>
    public static string RefusalMessage(string path) =>
        $"'{Path.GetFileName(path)}' is a file of this run that stays where it is, so it was not replaced.";

    /// <summary>
    /// Refuses every delivery that would replace an input that stays. A refused file stays itself, so the delivery that
    /// would take its place is looked at again. A dry run marks those that only the real run can tell.
    /// </summary>
    /// <param name="refuse">Fails the job of a delivery and ends it.</param>
    public void Settle(Action<Delivery> refuse)
    {
        var refused = new HashSet<FileJob>();
        var toCheck = new Queue<Delivery>(_deliveries.Where(d => _replaced.ContainsKey(d.Job)));
        while (toCheck.TryDequeue(out Delivery? delivery))
        {
            if (!_replaced.TryGetValue(delivery.Job, out LineageCounter.Original? replaced))
            {
                continue;
            }

            bool changed = false;
            switch (_lineages.StayOf(replaced, delivery.Job))
            {
                case Stay.Certain when delivery.Claim!.Kind.IsComparedAtRun() || delivery.Job.NameIsGuess:
                    LeaveInPlace(delivery);
                    changed = true;
                    break;
                case Stay.Certain:
                    _replaced.Remove(delivery.Job);
                    refused.Add(delivery.Job);
                    refuse(delivery);
                    changed = true;
                    break;
                case Stay.Possible:
                    changed = MarkOpen(delivery.Job);
                    break;
            }

            if (changed && _sources.TryGetValue(delivery.Job, out LineageCounter.Original? source) && _replacers.TryGetValue(source, out List<Delivery>? next))
            {
                next.ForEach(toCheck.Enqueue);
            }
        }

        _deliveries.RemoveAll(d => refused.Contains(d.Job));
    }

    /// <summary>Puts the deliveries in order and returns the steps that wait for nothing; <see cref="Finish"/> gives the others.</summary>
    public IReadOnlyList<DeliveryStep> Start()
    {
        var steps = new List<DeliveryStep>();
        var stepOf = new Dictionary<FileJob, DeliveryStep>();
        var alone = new HashSet<FileJob>();
        foreach (Delivery delivery in _deliveries.Where(d => !stepOf.ContainsKey(d.Job)))
        {
            var step = new DeliveryStep(CircleOf(delivery, stepOf, alone));
            steps.Add(step);
            foreach (Delivery member in step.Deliveries)
            {
                stepOf[member.Job] = step;
                if (_replaced.TryGetValue(member.Job, out LineageCounter.Original? replaced))
                {
                    _waiting[replaced] = step;
                }
            }

            _open[step] = 0;
        }

        foreach (Delivery delivery in _deliveries)
        {
            if (WaitingFor(delivery, stepOf[delivery.Job]) is { } waiting)
            {
                _open[waiting]++;
            }
        }

        return steps.FindAll(step => _open[step] == 0);
    }

    /// <summary>The steps that waited for nothing but <paramref name="done"/>.</summary>
    public IEnumerable<DeliveryStep> Finish(DeliveryStep done)
    {
        _open.Remove(done);
        foreach (Delivery delivery in done.Deliveries)
        {
            if (WaitingFor(delivery, done) is { } waiting && --_open[waiting] == 0)
            {
                yield return waiting;
            }
        }
    }

    /// <summary>True when the input <paramref name="delivery"/> would replace stays, now that its own results have ended.</summary>
    public bool MustNotReplace(Delivery delivery) =>
        _replaced.TryGetValue(delivery.Job, out LineageCounter.Original? replaced) && _lineages.StayOf(replaced, delivery.Job) == Stay.Certain;

    /// <summary>The member of <paramref name="step"/> that takes the place of the input <paramref name="delivery"/> brings.</summary>
    public Delivery ReplacerOf(Delivery delivery, DeliveryStep step) =>
        step.Deliveries.Single(other => _replaced[other.Job] == _sources[delivery.Job]);

    private static bool MayReplace(ClaimKind kind) =>
        kind is ClaimKind.Replace or ClaimKind.ReplaceWithBackup or ClaimKind.MayReplace or ClaimKind.MayReplaceWithBackup;

    /// <summary>Dry run only: returns false when the job was marked before.</summary>
    private static bool MarkOpen(FileJob job)
    {
        bool known = job.PreviewMarker is not null || job.MayFailAtRun;
        job.MayFailAtRun = true;
        job.PreviewClaim = job.PreviewClaim switch
        {
            ClaimKind.Replace => ClaimKind.MayReplace,
            ClaimKind.ReplaceWithBackup => ClaimKind.MayReplaceWithBackup,
            _ => job.PreviewClaim,
        };
        return !known;
    }

    /// <summary>
    /// Dry run only: the file there stays, so the job finds its own bytes in it or fails. Neither replaces it.
    /// </summary>
    private void LeaveInPlace(Delivery delivery)
    {
        var claim = new DestinationClaim(delivery.Claim!.Path, ClaimKind.ComparedAtRun, BackupPath: null);
        delivery.Job.MayFailAtRun |= delivery.Job.NameIsGuess;
        _replaced.Remove(delivery.Job);
        _deliveries[_place[delivery.Job]] = delivery with { Claim = claim };
        delivery.Job.PreviewClaim = claim.Kind;
        if (delivery.Job.KeepsOriginal is KeepReason.None or KeepReason.Claimed)
        {
            delivery.Job.KeepsOriginal = KeepReason.NotReplaced;
        }

        _lineages.AddDelivery(delivery.Job, claim);
    }

    /// <summary>
    /// The delivery alone, or with the others it trades names with: each takes the place of the input the next one brings.
    /// One claim takes one name, so going back from a file to the one that takes its place never forks.
    /// </summary>
    /// <param name="start">The delivery.</param>
    /// <param name="stepOf">The deliveries that have their step, which a new circle cannot contain.</param>
    /// <param name="alone">The deliveries known to be in no circle; those found out here are added.</param>
    private List<Delivery> CircleOf(Delivery start, Dictionary<FileJob, DeliveryStep> stepOf, HashSet<FileJob> alone)
    {
        if (!_replaced.ContainsKey(start.Job) || alone.Contains(start.Job))
        {
            return [start];
        }

        var circle = new List<Delivery> { start };
        var seen = new HashSet<FileJob> { start.Job };
        while (PreviousOf(circle[^1]) is { } previous && !stepOf.ContainsKey(previous.Job) && !alone.Contains(previous.Job))
        {
            if (previous.Job == start.Job)
            {
                return circle;
            }

            if (!seen.Add(previous.Job))
            {
                // The start hangs on a circle without being part of it.
                return [start];
            }

            circle.Add(previous);
        }

        // The way back ends, so none of these is in a circle.
        alone.UnionWith(seen);
        return [start];
    }

    /// <summary>The delivery that takes the place of the input <paramref name="delivery"/> brings.</summary>
    private Delivery? PreviousOf(Delivery delivery) =>
        _sources.TryGetValue(delivery.Job, out LineageCounter.Original? source) && _replacers.TryGetValue(source, out List<Delivery>? replacers)
            ? replacers.Find(r => _replaced.ContainsKey(r.Job))
            : null;

    /// <summary>The other step that takes the place of the input <paramref name="delivery"/> brings; null when there is none.</summary>
    private DeliveryStep? WaitingFor(Delivery delivery, DeliveryStep own) =>
        _sources.TryGetValue(delivery.Job, out LineageCounter.Original? source) && _waiting.TryGetValue(source, out DeliveryStep? waiting) && waiting != own
            ? waiting
            : null;
}
