using System.Collections.Concurrent;

namespace Rechner.Updates;

/// <summary>One writing job per machine at a time inside this app: the start of an install and the daily refresh take the same lock, so neither finds the agent busy with the other.</summary>
public sealed class MachineLocks
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <summary>The lock of a machine, given back by disposing it; null when it is not free within <paramref name="wait"/>.</summary>
    public async Task<IDisposable?> TryEnter(string hostId, TimeSpan wait, CancellationToken ct)
    {
        var one = _locks.GetOrAdd(hostId, _ => new SemaphoreSlim(1, 1));
        return await one.WaitAsync(wait, ct) ? new Held(one) : null;
    }

    private sealed class Held(SemaphoreSlim one) : IDisposable
    {
        public void Dispose() => one.Release();
    }
}
