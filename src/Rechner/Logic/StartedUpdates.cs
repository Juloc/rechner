using System.Collections.Concurrent;

namespace Rechner.Updates;

/// <summary>
/// What a person started a moment ago, kept in memory: the list of the source may still say "waiting for a start" right after the order, and a key that reads that would fall back to ready. A started item reads as running until the source
/// says so itself (it carries the job then), for at most <see cref="Keep"/>. Also the last "Update all" of a person, so the key in the head says how far all of them are.
/// </summary>
public sealed class StartedUpdates(TimeProvider time)
{
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(60), KeepBatch = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<(string Person, string Id), (Guid Job, DateTimeOffset At)> _started = new();
    private readonly ConcurrentDictionary<string, (UpdateBatch Batch, DateTimeOffset At)> _batches = new();

    public void Note(string? person, string id, Guid job) => _started[(person ?? "", id)] = (job, time.GetUtcNow());

    /// <summary>The list with the just started items running under their job.</summary>
    public UpdateListing Over(string? person, UpdateListing list)
    {
        if (list.Problem != UpdateProblem.None || _started.IsEmpty) return list;
        List<UpdateItem>? items = null;
        var now = time.GetUtcNow();
        for (var i = 0; i < list.Items.Count; i++)
        {
            var item = list.Items[i];
            var key = (person ?? "", item.Id);
            if (!_started.TryGetValue(key, out var s)) continue;
            // the source knows about it (it runs, or it ended under this job), or the word is old: from here on the source speaks
            if (now - s.At > Keep || item.State is UpdateStates.Running or UpdateStates.Done || item.JobId == s.Job && item.State != UpdateStates.Ready) { _started.TryRemove(key, out _); continue; }
            (items ??= [.. list.Items])[i] = item with { State = UpdateStates.Running, JobId = s.Job };
        }
        return items is null ? list : list with { Items = items };
    }

    public void All(string? person, IReadOnlyList<string> started, int refused) =>
        _batches[person ?? ""] = (new UpdateBatch(started.ToHashSet(StringComparer.Ordinal), refused), time.GetUtcNow());

    /// <summary>The last "Update all" of a person while it is fresh; <paramref name="running"/> says whether one of its items runs now, and the first time none does is kept as its end.</summary>
    public UpdateBatch? Batch(string? person, Func<IReadOnlySet<string>, bool> running)
    {
        if (!_batches.TryGetValue(person ?? "", out var b) || time.GetUtcNow() - b.At >= KeepBatch) return null;
        if (b.Batch.Ended is null && !running(b.Batch.Started)) _batches[person ?? ""] = b = (b.Batch with { Ended = time.GetUtcNow() }, b.At);
        return b.Batch;
    }
}
