using System.Collections.Concurrent;
using Rechner.Updates;

namespace Rechner.Hosts;

/// <summary>
/// What the first page remembers of jobs: the restarts of services it ordered (the agent answers only at the end, so the order runs beside the post), and when a finished run was first seen, so its row stays green for
/// <see cref="DoneFor"/> and then goes. Only in memory: after a restart of the app a finished job is simply not shown.
/// </summary>
public sealed class JobMemory(TimeProvider time)
{
    public static readonly TimeSpan DoneFor = TimeSpan.FromSeconds(6);
    /// <summary>A run that ended longer ago than this when it is first seen is old news.</summary>
    public static readonly TimeSpan News = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _done = new();
    private readonly ConcurrentDictionary<(string Host, string Unit), (JobPhase Phase, DateTimeOffset At)> _services = new();

    /// <summary>Whether a run that ended at <paramref name="ended"/> still shows as done.</summary>
    public bool ShowsDone(Guid run, DateTimeOffset ended)
    {
        var now = time.GetUtcNow();
        foreach (var (key, at) in _done)
            if (now - at > TimeSpan.FromHours(1)) _done.TryRemove(key, out _);
        if (_done.TryGetValue(run, out var first)) return now - first < DoneFor;
        if (now - ended > News) return false;
        _done[run] = now;
        return true;
    }

    public bool TryStart(string host, string unit)
    {
        if (_services.TryGetValue((host, unit), out var old) && old.Phase == JobPhase.Running && time.GetUtcNow() - old.At < TimeSpan.FromMinutes(3)) return false;
        _services[(host, unit)] = (JobPhase.Running, time.GetUtcNow());
        return true;
    }

    public void End(string host, string unit, JobPhase phase) => _services[(host, unit)] = (phase, time.GetUtcNow());

    /// <summary>The services of these machines whose restart runs, just worked, or failed in the last minute.</summary>
    public IEnumerable<MachineJob> Services(IReadOnlySet<string> hosts)
    {
        var now = time.GetUtcNow();
        foreach (var (key, value) in _services)
        {
            if (!hosts.Contains(key.Host)) continue;
            var age = now - value.At;
            var shown = value.Phase switch { JobPhase.Running => age < TimeSpan.FromMinutes(3), JobPhase.Done => age < DoneFor, _ => age < News };
            if (shown) yield return new(key.Host, NeedKind.Service, key.Unit, value.Phase);
        }
    }
}
