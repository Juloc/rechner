using System.Collections.Concurrent;

namespace Rechner.Updates;

/// <summary>
/// The number the head of the updates page last showed, per JulOS person, for the badge of the menu (which must not wait). Kept ten minutes and dropped when an install starts or ends;
/// without it the badge counts what the sources hold in memory.
/// </summary>
public sealed class WaitingCounts(TimeProvider time)
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, int Count)> _known = new();

    public void Set(string? person, int count) => _known[person ?? ""] = (time.GetUtcNow(), count);

    public int? Get(string? person) => _known.TryGetValue(person ?? "", out var k) && time.GetUtcNow() - k.At < Keep ? k.Count : null;

    public void Clear() => _known.Clear();
}
