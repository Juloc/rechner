namespace Rechner.Hosts;

/// <summary>
/// Whether somebody is looking at the performance page: the page's service tells it on every request (<see cref="Touch"/>), and the sampler reads it to choose between every 5 seconds and every minute.
/// Only a time in memory; a restart forgets it, which only means one slow round.
/// </summary>
public sealed class ViewTracker(TimeProvider time)
{
    /// <summary>How long after the last request somebody still counts as looking (the page does not refresh by itself, so a person reads it for a while).</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    private long _last = long.MinValue;

    private TaskCompletionSource _wake = NewWake();

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Tells that somebody looks. When nobody did until now, it also wakes <see cref="WaitAsync"/>, so the fast rounds start at once and not after the rest of a minute.</summary>
    public void Touch()
    {
        var was = Looking;
        Interlocked.Exchange(ref _last, time.GetUtcNow().UtcTicks);
        if (!was) _wake.TrySetResult();
    }

    /// <summary>Waits for <paramref name="delay"/>, or less when <see cref="Touch"/> starts somebody's looking meanwhile. A cancel throws <see cref="OperationCanceledException"/>.</summary>
    public async Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        var wake = _wake;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try { await await Task.WhenAny(Task.Delay(delay, time, stop.Token), wake.Task.WaitAsync(stop.Token)); }
        finally
        {
            await stop.CancelAsync();
            if (wake.Task.IsCompleted) Interlocked.CompareExchange(ref _wake, NewWake(), wake);
        }
    }

    public bool Looking => Interlocked.Read(ref _last) is var last && last != long.MinValue && time.GetUtcNow().UtcTicks - last < Window.Ticks;
}
