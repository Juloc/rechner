using Rechner.Hosts;

namespace Rechner;

/// <summary>Filters, the search, the order and the tree of the processes: pure, so a test can ask them without a machine.</summary>
public static class ProcessRules
{
    public static readonly string[] Filters = ["all", "mine", "system", "container", "attention"];
    public static readonly string[] SortKeys = ["name", "state", "origin", "pid", "user", "cpu", "ram", "up"];
    public const string DefaultSort = "cpu";

    /// <summary>"Needs a look": a process that hangs or is a zombie, or that holds a core nearly alone.</summary>
    public static bool NeedsLook(ProcessInfo p) => p.State is ProcState.Hang or ProcState.Zombie || p.Cpu >= 80;

    public static bool InFilter(ProcessInfo p, string filter) => filter switch
    {
        "mine" => p.Origin.Kind == OriginKind.User,
        "system" => p.Origin.Kind is OriginKind.System or OriginKind.Service or OriginKind.Schedule,
        "container" => p.Origin.Kind == OriginKind.Container,
        "attention" => NeedsLook(p),
        _ => true,
    };

    public static bool Matches(ProcessInfo p, string search) =>
        search.Length == 0 || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.User.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(search, StringComparison.Ordinal);

    public static ProcessCounts Count(IReadOnlyList<ProcessInfo> all) =>
        new(all.Count, all.Count(p => InFilter(p, "mine")), all.Count(p => InFilter(p, "system")), all.Count(p => InFilter(p, "container")), all.Count(NeedsLook));

    /// <summary>A key that is not on the list is the default (the service whitelists it again, as the table's sort asks).</summary>
    public static string SortKey(string? key) => key is not null && Array.IndexOf(SortKeys, key) >= 0 ? key : DefaultSort;

    public static string FilterKey(string? key) => key is not null && Array.IndexOf(Filters, key) >= 0 ? key : "all";

    /// <summary>The flat list: the rows that pass the filter and the search, in the asked order; ties by name, so the order is the same on every request.</summary>
    public static List<ProcessInfo> Flat(IReadOnlyList<ProcessInfo> all, string filter, string search, string sort, bool descending)
    {
        var rows = all.Where(p => InFilter(p, filter) && Matches(p, search)).ToList();
        IOrderedEnumerable<ProcessInfo> ordered = sort switch
        {
            "name" => Dir(rows, p => p.Name, descending, StringComparer.OrdinalIgnoreCase),
            "state" => Dir(rows, p => (int)p.State, descending),
            "origin" => Dir(rows, p => p.Origin.Kind + ":" + p.Origin.Name, descending, StringComparer.OrdinalIgnoreCase),
            "pid" => Dir(rows, p => p.Pid, descending),
            "user" => Dir(rows, p => p.User, descending, StringComparer.OrdinalIgnoreCase),
            "ram" => Dir(rows, p => p.RamMb, descending),
            "up" => Dir(rows, p => p.UptimeMinutes ?? -1, descending),
            _ => Dir(rows, p => p.Cpu, descending),
        };
        return ordered.ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Pid).ToList();
    }

    private static IOrderedEnumerable<ProcessInfo> Dir<TKey>(List<ProcessInfo> rows, Func<ProcessInfo, TKey> key, bool descending, IComparer<TKey>? comparer = null) =>
        descending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);

    /// <summary>
    /// The tree: the rows that pass the filter and the search, and every row above them (so a match is never alone), in the order they come (depth first). The parent is a row of the list, so a row whose parent is gone is a root.
    /// </summary>
    public static List<ProcessInfo> Tree(IReadOnlyList<ProcessInfo> all, string filter, string search)
    {
        var byPid = all.ToDictionary(p => p.Pid);
        var keep = new HashSet<int>();
        foreach (var p in all)
        {
            if (!(InFilter(p, filter) && Matches(p, search))) continue;
            for (var at = p; keep.Add(at.Pid) && byPid.TryGetValue(at.ParentPid, out var up); at = up) { }
        }
        return all.Where(p => keep.Contains(p.Pid)).ToList();
    }

    /// <summary>
    /// The children of a row for the table, which draws two levels under a root: a row deeper than that stands with the children of its ancestor of the first level (it is listed after the rows above it, so the order of a branch is kept).
    /// </summary>
    public static Dictionary<int, List<ProcessInfo>> Children(IReadOnlyList<ProcessInfo> rows)
    {
        var present = rows.ToDictionary(p => p.Pid);
        var map = new Dictionary<int, List<ProcessInfo>>();
        foreach (var p in rows)
        {
            if (!present.TryGetValue(p.ParentPid, out var owner)) continue;
            // the third level and deeper: walk up to the row of the first level
            while (p.Depth >= 3 && owner.Depth > 1 && present.TryGetValue(owner.ParentPid, out var up)) owner = up;
            (map.TryGetValue(owner.Pid, out var list) ? list : map[owner.Pid] = []).Add(p);
        }
        return map;
    }

    public static bool IsRoot(IReadOnlyList<ProcessInfo> rows, ProcessInfo p) => p.Depth == 0 || rows.All(r => r.Pid != p.ParentPid);
}

public static class ServiceRules
{
    public static readonly string[] Filters = ["all", "running", "failed", "off"];

    public static string FilterKey(string? key) => key is not null && Array.IndexOf(Filters, key) >= 0 ? key : "all";

    public static bool InFilter(MachineService s, string filter) => filter switch
    {
        "running" => s.State is ServiceState.Run or ServiceState.Start,
        "failed" => s.State == ServiceState.Fail,
        "off" => s.State == ServiceState.Off,
        _ => true,
    };

    public static ServiceCounts Count(IReadOnlyList<MachineService> all) => new(all.Count, all.Count(s => InFilter(s, "running")), all.Count(s => InFilter(s, "failed")), all.Count(s => InFilter(s, "off")));

    /// <summary>Failed ones first (they are why a person looks), then the others in the order the machine lists them.</summary>
    public static List<MachineService> Rows(IReadOnlyList<MachineService> all, string filter, string search) =>
        all.Where(s => InFilter(s, filter) && (search.Length == 0 || s.Name.Contains(search, StringComparison.OrdinalIgnoreCase))).OrderBy(s => s.State == ServiceState.Fail ? 0 : 1).ToList();    // OrderBy is stable
}

public static class UpdateRules
{
    public static readonly string[] Filters = ["all", "security", "kernel", "normal"];

    public static string FilterKey(string? key) => key is not null && Array.IndexOf(Filters, key) >= 0 ? key : "all";

    public static bool InFilter(PackageUpdate p, string filter) => filter switch
    {
        "security" => p.Kind == PackageKind.Security,
        "kernel" => p.Kind == PackageKind.Kernel,
        "normal" => p.Kind == PackageKind.Normal,
        _ => true,
    };

    public static UpdateCounts Count(IReadOnlyList<HostUpdates> hosts)
    {
        var all = hosts.SelectMany(h => h.Packages).ToList();
        return new(all.Count, all.Count(p => p.Kind == PackageKind.Security), all.Count(p => p.Kind == PackageKind.Kernel), all.Count(p => p.Kind == PackageKind.Normal));
    }

    /// <summary>Every machine stays (one that has nothing to install says so), its packages are the ones that match; a machine keeps its head even when nothing of it matches the search.</summary>
    public static List<HostUpdates> Filtered(IReadOnlyList<HostUpdates> hosts, string filter, string search) =>
        hosts.Select(h => h with { Packages = h.Packages.Where(p => InFilter(p, filter) && (search.Length == 0 || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList() }).ToList();
}

public static class MachineChoice
{
    /// <summary>The machine of the address; one that is unknown or not asked for is the first one that is on (a page about one machine always has one), or the first of the list.</summary>
    public static HostSummary Pick(IReadOnlyList<HostSummary> hosts, string? id) =>
        hosts.FirstOrDefault(h => h.Id == id) ?? hosts.FirstOrDefault(h => h.Online) ?? hosts[0];
}
