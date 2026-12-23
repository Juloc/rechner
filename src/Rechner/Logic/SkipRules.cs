using System.Security.Cryptography;
using System.Text;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>What "skip this version" means. Pure, so a test asks it without a server.</summary>
public static class SkipRules
{
    /// <summary>How long a skip of an update the list no longer names is kept.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(180);

    /// <summary>The fingerprint of a set of waiting packages: their names and new versions, in any order. Empty when nothing waits.</summary>
    public static string Mark(IReadOnlyList<PackageUpdate> packages) => packages.Count == 0 ? ""
        : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", packages.Select(p => p.Name + " " + p.New).Order(StringComparer.Ordinal)))));

    /// <summary>Whether this row may be put aside: it waits, was put back or failed. A running one, one whose end nobody can tell and a half set up machine stay in sight.</summary>
    public static bool CanSkip(BoardRow r) => r.Mark.Length > 0 && !r.Broken && r.State is UpdateStates.Ready or UpdateStates.PutBack or UpdateStates.Failed;

    public static bool IsSkipped(BoardRow r, IReadOnlyDictionary<string, string> skips) => CanSkip(r) && skips.TryGetValue(r.Id, out var version) && version == r.Mark;

    /// <summary>The groups without the skipped rows (a group left empty is gone), and the skipped rows in the order of the list.</summary>
    public static (IReadOnlyList<BoardGroup> Groups, IReadOnlyList<BoardRow> Skipped) Apply(IReadOnlyList<BoardGroup> groups, IReadOnlyDictionary<string, string> skips)
    {
        if (skips.Count == 0) return (groups, []);
        var skipped = new List<BoardRow>();
        var left = new List<BoardGroup>(groups.Count);
        foreach (var g in groups)
        {
            var rows = new List<BoardRow>(g.Rows.Count);
            foreach (var r in g.Rows) (IsSkipped(r, skips) ? skipped : rows).Add(r);
            if (rows.Count > 0) left.Add(g with { Rows = rows });
        }
        return (left, skipped);
    }

    /// <summary>A machine whose rows are all skipped stays in sight, with how many it has put aside: it is not up to date.</summary>
    public static IReadOnlyList<QuietMachine> Left(IReadOnlyList<QuietMachine> quiet, IReadOnlyList<BoardGroup> before, IReadOnlyList<BoardGroup> after, IReadOnlyList<BoardRow> skipped, IReadOnlyList<HostSummary> hosts)
    {
        if (skipped.Count == 0) return quiet;
        var all = quiet.ToList();
        foreach (var g in before)
        {
            if (g.Machine is null || after.Any(a => a.Machine == g.Machine)) continue;
            var n = g.Rows.Count;
            var at = all.FindIndex(q => q.Name == g.Machine);
            if (at >= 0) all[at] = all[at] with { Skipped = n };
            else all.Add(new QuietMachine(g.Machine, g.Problem, g.Off, g.ListsCheckedAt, g.ListsOld, false, hosts.FirstOrDefault(h => h.Name == g.Machine)?.Os ?? "", g.Docker, n));
        }
        return all;
    }

    /// <summary>
    /// The rows of the table that say nothing any more: the list now names another version (<paramref name="marks"/> is what it names, by item id), or the list no longer names the update and the skip is older than <see cref="Keep"/>.
    /// </summary>
    public static IReadOnlyList<string> Stale(IReadOnlyList<Skip> skips, IReadOnlyDictionary<string, string> marks, DateTimeOffset now) =>
        [.. skips.Where(s => marks.TryGetValue(s.ItemId, out var mark) ? mark != s.Version : now - s.At > Keep).Select(s => s.ItemId)];

    /// <summary>The person's skips by item id; <paramref name="held"/> are those the source itself holds (only the made-up one).</summary>
    public static IReadOnlyDictionary<string, string> Merge(IReadOnlyList<Skip> skips, IReadOnlyDictionary<string, string>? held)
    {
        var all = new Dictionary<string, string>(held ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (var s in skips) all[s.ItemId] = s.Version;
        return all;
    }
}
