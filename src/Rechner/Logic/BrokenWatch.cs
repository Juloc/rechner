using System.Collections.Concurrent;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Since when each machine has been half set up in the same way. A package program at work looks half set up too, and the reading names no lock: only what has not changed for <see cref="SystemRunRules.Wait"/> is called half set up and offered a repair.
/// In memory: after a restart of Rechner the wait starts again.
/// </summary>
public sealed class BrokenWatch
{
    private readonly ConcurrentDictionary<string, (string Seen, DateTimeOffset Since)> _seen = new(StringComparer.Ordinal);

    /// <summary>The reading, marked <see cref="HostUpdates.Unsettled"/> while it is not quiet long enough. <paramref name="last"/> is the machine's newest run: a repair verdict of it was waited for already.</summary>
    public HostUpdates Apply(HostUpdates h, SystemRun? last, DateTimeOffset now)
    {
        if (h.Problem != HostProblem.None) return h;
        var verdict = last is { Code: "repair", Over: true, EndedAt: { } ended } && now - ended < BoardRules.ShowRunFor;
        // an agent that cannot audit cannot take the job's own word back
        if (!h.Broken && h.AuditUnknown && verdict) return h with { Broken = true };
        if (!h.Broken) { _seen.TryRemove(h.HostId, out _); return h; }
        var seen = string.Join(",", (h.BrokenNames ?? []).Order(StringComparer.Ordinal));
        var since = _seen.AddOrUpdate(h.HostId, (seen, now), (_, was) => was.Seen == seen ? was : (seen, now)).Since;
        return verdict || now - since >= SystemRunRules.Wait ? h : h with { Unsettled = true };
    }
}
