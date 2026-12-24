using System.Collections.Concurrent;

namespace Rechner.Hosts;

/// <summary>
/// Which machines somebody looks at on the performance page: the page's service tells it on every request (<see cref="Touch"/>), and the sampler reads it: the watched ones every 5 seconds, the others every minute.
/// Only times in memory, one per machine; a restart forgets them, which only means one slow round.
/// </summary>
public sealed class ViewTracker(TimeProvider time)
{
    /// <summary>How long after the last request somebody still counts as looking: the page asks by itself every few seconds (<see cref="HostsTicker"/>), so the fast sampling stops soon after it is left.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _last = new(StringComparer.Ordinal);

    public void Touch(string hostId) => _last[hostId] = time.GetUtcNow();

    public bool Watched(string hostId) => _last.TryGetValue(hostId, out var at) && time.GetUtcNow() - at < Window;

    /// <summary>Whether any machine is watched.</summary>
    public bool Looking
    {
        get
        {
            foreach (var entry in _last)
                if (time.GetUtcNow() - entry.Value >= Window) _last.TryRemove(entry);
            return !_last.IsEmpty;
        }
    }
}
