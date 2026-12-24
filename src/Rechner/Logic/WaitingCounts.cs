using System.Collections.Concurrent;

namespace Rechner.Updates;

/// <summary>
/// The number the list of the updates page last showed, per JulOS person, for the badge of the menu (which must not wait). Kept ten minutes and dropped when an install starts or ends;
/// without it the badge counts what the sources hold in memory, less what the person has skipped. Whether a security update waits and how many are skipped are remembered without an end: the sources do not know either.
/// </summary>
public sealed class WaitingCounts(TimeProvider time)
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, int Count)> _known = new();
    private readonly ConcurrentDictionary<string, (bool Security, int Skipped)> _last = new();
    private readonly ConcurrentDictionary<string, bool> _read = new();

    public void Set(string? person, int count, bool security, int skipped)
    {
        _known[person ?? ""] = (time.GetUtcNow(), count);
        _last[person ?? ""] = (security, skipped);
        _read[person ?? ""] = true;
    }

    /// <summary>What a page of one update knows before the list was ever read: whether a security update waits and how many are skipped. The list's own reading stands over it.</summary>
    public void Learn(string? person, bool security, int skipped) => _last.TryAdd(person ?? "", (security, skipped));

    /// <summary>Whether the list of this person was read since the app started, by its page or by <see cref="FirstCounts"/>.</summary>
    public bool Read(string? person) => _read.ContainsKey(person ?? "");

    public int? Get(string? person) => _known.TryGetValue(person ?? "", out var k) && time.GetUtcNow() - k.At < Keep ? k.Count : null;

    public bool Security(string? person) => _last.TryGetValue(person ?? "", out var l) && l.Security;

    public int Skipped(string? person) => _last.TryGetValue(person ?? "", out var l) ? l.Skipped : 0;

    /// <summary>The person skipped one (+1) or shows one again (-1): the number held is no longer right.</summary>
    public void Move(string? person, int skipped)
    {
        _known.TryRemove(person ?? "", out _);
        _last.AddOrUpdate(person ?? "", (false, Math.Max(0, skipped)), (_, l) => (l.Security, Math.Max(0, l.Skipped + skipped)));
    }

    public void Clear() => _known.Clear();
}
