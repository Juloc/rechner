namespace Rechner.Hosts;

/// <summary>
/// Whether somebody is looking at the performance page: the page's service tells it on every request (<see cref="Touch"/>), and the sampler reads it to choose between every 5 seconds and every minute.
/// Only a time in memory; a restart forgets it, which only means one slow round.
/// </summary>
public sealed class ViewTracker(TimeProvider time)
{
    /// <summary>How long after the last request somebody still counts as looking: the page asks by itself every few seconds (<see cref="HostsTicker"/>), so the fast sampling stops soon after it is left.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    private long _last = long.MinValue;

    public void Touch() => Interlocked.Exchange(ref _last, time.GetUtcNow().UtcTicks);

    public bool Looking => Interlocked.Read(ref _last) is var last && last != long.MinValue && time.GetUtcNow().UtcTicks - last < Window.Ticks;
}
