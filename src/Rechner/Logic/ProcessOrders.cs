using System.Security.Cryptography;
using Rechner.Hosts;

namespace Rechner;

/// <summary>
/// The order of the rows of each open processes page, so a row keeps its place while its numbers change: an ended process goes, a new one is added at the end. A view is named by a random token the page puts into its part's address,
/// belongs to the person who made it, and is only in memory: at most <see cref="Views"/>, gone after <see cref="Unused"/> without use. A token nobody knows gets the usual order (and keeps it from then on).
/// </summary>
public sealed class ProcessOrders(TimeProvider time)
{
    public const int Views = 200;
    public static readonly TimeSpan Unused = TimeSpan.FromMinutes(10);

    private sealed class View(Guid person)
    {
        public Guid Person => person;
        public Dictionary<(int Pid, string Name), int> Places = [];
        public DateTimeOffset Used;
    }

    private readonly Dictionary<string, View> _views = new(StringComparer.Ordinal);

    public static string NewToken() => RandomNumberGenerator.GetHexString(32, lowercase: true);

    public int Count { get { lock (_views) return _views.Count; } }

    /// <summary><paramref name="rows"/> (in the usual order) in the places the view <paramref name="token"/> holds. Without a well-formed token, or with another person's, the rows come back as they are.</summary>
    public IReadOnlyList<ProcessInfo> Keep(string? token, Guid person, IReadOnlyList<ProcessInfo> rows)
    {
        if (token is not { Length: 32 } || !token.All(char.IsAsciiHexDigitLower)) return rows;
        lock (_views)
        {
            var now = time.GetUtcNow();
            foreach (var (key, old) in _views.Where(v => now - v.Value.Used > Unused).ToList()) _views.Remove(key);
            if (!_views.TryGetValue(token, out var view))
            {
                if (_views.Count >= Views) _views.Remove(_views.MinBy(v => v.Value.Used).Key);
                _views[token] = view = new View(person);
            }
            else if (view.Person != person) return rows;
            else rows = rows.OrderBy(p => view.Places.GetValueOrDefault((p.Pid, p.Name), int.MaxValue)).ToList();      // a stable sort: the new ones keep the usual order at the end
            var places = new Dictionary<(int, string), int>(rows.Count);
            for (var i = 0; i < rows.Count; i++) places.TryAdd((rows[i].Pid, rows[i].Name), i);
            view.Places = places;
            view.Used = now;
            return rows;
        }
    }
}
