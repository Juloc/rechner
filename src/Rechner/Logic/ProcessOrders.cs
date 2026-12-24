using System.Security.Cryptography;
using Rechner.Hosts;

namespace Rechner;

/// <summary>
/// The places of the rows of each open processes page, so a row stays where it is while its numbers change. In the flat list an ended process keeps its row, marked <see cref="ProcState.Ended"/>, until a new one takes the place (at the earliest
/// <see cref="Shown"/> after the end was shown); a new one goes to the end when no ended place is free. In the tree an ended process goes and a new one is added at the end. A view is named by a random token the page puts into its part's
/// address, belongs to the person who made it, and is only in memory: at most <see cref="Views"/>, gone after <see cref="Unused"/> without use. A token nobody knows gets the usual order (and keeps it from then on).
/// </summary>
public sealed class ProcessOrders(TimeProvider time)
{
    public const int Views = 200;
    public static readonly TimeSpan Unused = TimeSpan.FromMinutes(10);
    /// <summary>How long an ended row stands before a new process may take its place: one round of the page.</summary>
    public static readonly TimeSpan Shown = HostsTicker.Step;

    private readonly record struct Place(ProcessInfo Row, DateTimeOffset? EndedAt);

    private sealed class View(Guid person)
    {
        public Guid Person => person;
        public List<Place> Places = [];
        public DateTimeOffset Used;
    }

    private readonly Dictionary<string, View> _views = new(StringComparer.Ordinal);

    public static string NewToken() => RandomNumberGenerator.GetHexString(32, lowercase: true);

    public int Count { get { lock (_views) return _views.Count; } }

    /// <summary>
    /// <paramref name="rows"/> (in the usual order) in the places the view <paramref name="token"/> holds. <paramref name="living"/> is every process of the machine, when the machine told them all: a row whose process is not among them has
    /// ended and keeps its place (the flat list); null lets a row that is not in <paramref name="rows"/> go. Without a well-formed token, or with another person's, the rows come back as they are.
    /// </summary>
    public IReadOnlyList<ProcessInfo> Keep(string? token, Guid person, IReadOnlyList<ProcessInfo> rows, IReadOnlyList<ProcessInfo>? living = null)
    {
        if (token is not { Length: 32 } || !token.All(char.IsAsciiHexDigitLower)) return rows;
        lock (_views)
        {
            var now = time.GetUtcNow();
            foreach (var (key, old) in _views.Where(v => now - v.Value.Used > Unused).ToList()) _views.Remove(key);
            List<Place> places;
            if (!_views.TryGetValue(token, out var view))
            {
                if (_views.Count >= Views) _views.Remove(_views.MinBy(v => v.Value.Used).Key);
                _views[token] = view = new View(person);
                places = [.. rows.Select(p => new Place(p, null))];
            }
            else if (view.Person != person) return rows;
            else places = living is null ? Ordered(view.Places, rows) : Held(view.Places, rows, living, now);
            view.Places = places;
            view.Used = now;
            return [.. places.Select(p => p.Row)];
        }
    }

    private static (int, string) Id(ProcessInfo p) => (p.Pid, p.Name);

    // the rows in the order they had; a stable sort, so the new ones keep the usual order at the end
    private static List<Place> Ordered(List<Place> before, IReadOnlyList<ProcessInfo> rows)
    {
        var at = new Dictionary<(int, string), int>(before.Count);
        for (var i = 0; i < before.Count; i++) at.TryAdd(Id(before[i].Row), i);
        return [.. rows.OrderBy(p => at.GetValueOrDefault(Id(p), int.MaxValue)).Select(p => new Place(p, null))];
    }

    // every place stays; a new process takes the first ended one that has been shown long enough, else the end
    private static List<Place> Held(List<Place> before, IReadOnlyList<ProcessInfo> rows, IReadOnlyList<ProcessInfo> living, DateTimeOffset now)
    {
        var alive = new Dictionary<(int, string), ProcessInfo>(living.Count);
        foreach (var p in living) alive.TryAdd(Id(p), p);
        var held = new HashSet<(int, string)>();
        var places = new List<Place>(before.Count);
        foreach (var place in before)
        {
            var id = Id(place.Row);
            // a row that only left the filter stays with its numbers: it has not ended
            if (alive.TryGetValue(id, out var p) && held.Add(id)) places.Add(new(p, null));
            else places.Add(new(place.Row with { State = ProcState.Ended }, place.EndedAt ?? now));
        }
        var free = 0;
        foreach (var p in rows)
        {
            if (!held.Add(Id(p))) continue;
            while (free < places.Count && !(places[free].EndedAt is { } at && now - at >= Shown)) free++;
            if (free < places.Count) places[free] = new(p, null);
            else places.Add(new(p, null));
        }
        return places;
    }
}
