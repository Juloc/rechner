using System.Globalization;
using System.Text.Json;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>One mounted disk of <c>/v1/host/sysinfo</c>.</summary>
public sealed record AgentDisk(string Mount, string Fs, long TotalBytes, long UsedBytes, long FreeBytes, double Percent);

/// <summary>What <c>/v1/host/sysinfo</c> of the agent says, as far as the app uses it. Missing or wrongly typed fields are 0, empty or null: an agent of an older version simply knows less (no <c>cpuCores</c> before 0.14.0).</summary>
public sealed record AgentSys(
    string Hostname, string Os, string Kernel, int Cpus, double? CpuPercent, IReadOnlyList<double> CpuCores, IReadOnlyList<double> Load, long UptimeSeconds,
    long MemTotal, long MemAvailable, IReadOnlyList<AgentDisk> Disks, long NetRxBytes, long NetTxBytes, string? BusiestIface, IReadOnlyList<(string Label, int C)> Temps, bool RebootRequired, string? NewKernel)
{
    /// <summary>Whether it is a Proxmox host; null when the agent does not say (an older one).</summary>
    public bool? Proxmox { get; init; }

    /// <summary>The agent says it runs in a container (<c>virt.kind</c>).</summary>
    public bool Container { get; init; }

    /// <summary>The mark of the running start of the kernel; null when the agent does not tell it.</summary>
    public string? BootId { get; init; }

    public double MemUsedPercent => MemTotal > 0 ? 100.0 * (MemTotal - MemAvailable) / MemTotal : 0;
    public AgentDisk? Root => Disks.FirstOrDefault(d => d.Mount == "/") ?? Disks.FirstOrDefault();

    /// <summary>The load of the processor in per cent: what the agent measured over all cores, else the one-minute load average per core (an agent before 0.14.0).</summary>
    public double CpuNow => CpuPercent ?? (Load.Count > 0 && Cpus > 0 ? Math.Min(100, 100 * Load[0] / Cpus) : 0);
}

/// <summary>
/// The pure mapping from what the agent answers (JSON, shapes in docs/AGENT.md) to the app's records. No I/O, no clock of its own: a test feeds it a body and a time. A command line may hold a secret in its arguments (a password on the line):
/// it goes into <see cref="ProcessInfo.Command"/> and nowhere else, and nothing in this file logs.
/// </summary>
public static class AgentMap
{
    // ---- reading JSON without failing -----------------------------------------------------------------------------------------------------------

    private static bool Prop(JsonElement e, string name, out JsonElement v)
    {
        v = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v);
    }

    private static string Str(JsonElement e, string name, string fallback = "") => Prop(e, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    private static double Num(JsonElement e, string name, double fallback = 0) => Prop(e, name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : fallback;

    private static long Long(JsonElement e, string name, long fallback = 0) => Prop(e, name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : fallback;

    private static bool Bool(JsonElement e, string name) => Prop(e, name, out var v) && v.ValueKind == JsonValueKind.True;

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) => Prop(e, name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static List<double> Numbers(JsonElement e, string name) => Items(e, name).Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out _)).Select(x => x.GetDouble()).Where(double.IsFinite).ToList();

    // ---- the list of JulOS (hosts door) ---------------------------------------------------------------------------------------------------------

    /// <summary>One machine of <c>GET /api/hosts/v1</c>. <paramref name="Agent"/> is null for a machine without an agent.</summary>
    public sealed record DoorHost(string Id, string Name, string? Os, DoorAgent? Agent);

    public sealed record DoorAgent(bool Online, string Version, string Kind, IReadOnlyList<string> Caps);

    public static IReadOnlyList<DoorHost> DoorHosts(JsonElement body)
    {
        var list = new List<DoorHost>();
        foreach (var h in Items(body, "hosts"))
        {
            var id = Str(h, "id");
            if (!Guid.TryParse(id, out var guid)) continue;                    // the id goes into an address later: only a GUID does
            DoorAgent? agent = Prop(h, "agent", out var a) && a.ValueKind == JsonValueKind.Object
                ? new(Bool(a, "online"), Str(a, "version"), Str(a, "kind"), Items(a, "caps").Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToList())
                : null;
            var name = Str(h, "name");
            list.Add(new(guid.ToString("D"), name.Length > 0 ? name : Str(h, "hostname", id), Prop(h, "os", out var os) && os.ValueKind == JsonValueKind.String ? os.GetString() : null, agent));
            if (list.Count == 20) break;                                       // the door gives at most 20
        }
        return list;
    }

    /// <summary>Whether the version of the agent is at least <paramref name="minimum"/>; an unreadable version is not.</summary>
    public static bool VersionAtLeast(string? version, string minimum) =>
        Version.TryParse(version, out var v) && Version.TryParse(minimum, out var m) && v >= m;

    // ---- sysinfo ---------------------------------------------------------------------------------------------------------------------------------

    public static AgentSys Sys(JsonElement b)
    {
        var mem = Prop(b, "memory", out var m) ? m : default;
        var disks = Items(b, "disks").Select(d => new AgentDisk(Str(d, "mount"), Str(d, "fs"), Long(d, "totalBytes"), Long(d, "usedBytes"), Long(d, "freeBytes"), Num(d, "percent"))).Where(d => d.TotalBytes > 0).ToList();
        long rx = 0, tx = 0, best = -1;
        string? iface = null;
        foreach (var n in Items(b, "network"))
        {
            long r = Long(n, "rxBytes"), t = Long(n, "txBytes");
            rx += r; tx += t;
            if (r + t > best) { best = r + t; iface = Str(n, "iface"); }
        }
        var temps = Items(b, "temps").Select(t => (Str(t, "label"), (int)Num(t, "c"))).Where(t => t.Item2 > 0).ToList();
        return new(Str(b, "hostname"), Str(b, "os"), Str(b, "kernel"), (int)Num(b, "cpuCount"), Prop(b, "cpuPercent", out var cp) && cp.ValueKind == JsonValueKind.Number ? Num(b, "cpuPercent") : null,
            Numbers(b, "cpuCores"), Numbers(b, "load"), Long(b, "uptimeSeconds"), Long(mem, "totalBytes"), Long(mem, "availableBytes"), disks, rx, tx, iface, temps, Bool(b, "rebootRequired"),
            Prop(b, "newKernel", out var nk) && nk.ValueKind == JsonValueKind.String ? nk.GetString() : null)
        {
            Proxmox = Prop(b, "proxmox", out var px) ? px.ValueKind is not (JsonValueKind.Null or JsonValueKind.False) : null,
            Container = Prop(b, "virt", out var virt) && Str(virt, "kind") == "container",
            BootId = Str(b, "bootId") is { Length: > 0 } boot ? boot : null,
        };
    }

    /// <summary><c>GET /v1/host/jobs</c>: the agent's last jobs; an entry without a job number is left out.</summary>
    public static IReadOnlyList<AgentJob> Jobs(JsonElement body)
    {
        var list = new List<AgentJob>();
        foreach (var j in Items(body, "jobs"))
        {
            var job = Str(j, "job");
            if (job.Length == 0) continue;
            var result = Prop(j, "result", out var r) ? r : default;
            list.Add(new(job, Str(j, "action"), Str(j, "state"), Count(j, "done"), Count(j, "total"), Str(result, "error") is { Length: > 0 } error ? error : null,
                Prop(result, "rebootRequired", out var reboot) && reboot.ValueKind is JsonValueKind.True or JsonValueKind.False ? reboot.GetBoolean() : null, Bool(result, "needsRepair"),
                Prop(j, "finishedAt", out var end) && end.ValueKind == JsonValueKind.Number && end.TryGetInt64(out var unix) && unix is > 0 and < 253_402_000_000 ? DateTimeOffset.FromUnixTimeSeconds(unix) : null));
        }
        return list;
    }

    private static int? Count(JsonElement e, string name) => Prop(e, name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= 0 ? n : null;

    // ---- processes -------------------------------------------------------------------------------------------------------------------------------

    private const double MiB = 1024.0 * 1024.0;

    private static ProcState StateOf(string letter) => letter switch { "R" => ProcState.Run, "D" => ProcState.Hang, "Z" => ProcState.Zombie, _ => ProcState.Sleep };

    private sealed record Row(int Pid, int Ppid, string Name, string User, string State, double Cpu, long Rss, int Threads, long Start, int Nice, string Cmd);

    /// <summary>Whether the agent says that its process list leaves nothing out (it cuts a long one).</summary>
    private const int MaxName = 60, MaxItems = 300;

    /// <summary>What <c>GET /v1/host/restart</c> says, with the words of the permission file from <c>/v1/health</c>. Names are cut; a code is kept only as the short word it is.</summary>
    public static RestartReading Restart(JsonElement body, JsonElement? health)
    {
        // the words not known: the restart is offered, the agent checks them at the order and refuses by itself
        var allow = health is { } h && Prop(h, "allow", out _) ? Items(h, "allow").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToHashSet(StringComparer.Ordinal) : null;
        static string? Some(JsonElement e, string name) => Str(e, name) is { Length: > 0 } v ? v : null;
        static List<RestartItem> List(JsonElement e, string name) =>
            Items(e, name).Take(MaxItems).Where(x => x.ValueKind == JsonValueKind.Object && Str(x, "name").Length > 0).Select(x => new RestartItem(Cut(Str(x, "name")), Str(x, "code"))).ToList();
        return new(HostProblem.None, Bool(body, "needed"), Some(body, "newKernel"), Bool(body, "kernelWaits"), Some(body, "blocked"), Str(body, "phase", "unknown"), Some(body, "job"),
            List(body, "fixed"), List(body, "missing"), allow?.Contains("reboot") ?? true, allow?.Contains("updates") ?? true, Some(body, "code"));
    }

    /// <summary>The running containers with a Compose project; null when Docker could not be read or the list was cut (then nobody can say what is not in it).</summary>
    public static IReadOnlyList<HostContainer>? Containers(JsonElement body) =>
        !Bool(body, "available") || Bool(body, "truncated") ? null
            : [.. Items(body, "containers").Where(c => c.ValueKind == JsonValueKind.Object && Str(c, "state") == "running" && Str(c, "project").Length > 0).Select(c => new HostContainer(Str(c, "project"), Str(c, "image")))];

    // never in the middle of a pair of characters
    private static string Cut(string name) => name.Length <= MaxName ? name : name[..(char.IsHighSurrogate(name[MaxName - 1]) ? MaxName - 1 : MaxName)];

    public static bool WholeList(JsonElement body) => Prop(body, "truncated", out var t) && t.ValueKind == JsonValueKind.False;

    /// <summary>
    /// <c>GET /v1/host/processes</c> as the tree in depth-first order (a parent before its children, brothers by pid; a process whose parent is not in the list is a root). <paramref name="track"/> is told each process (host-independent: pid, start, cpu)
    /// and gives back the last values of its load, so the panel can draw a line. The origin is derived from the chain of parents: the first process under init is a service, a container's shim makes its descendants of that container, cron's
    /// children are scheduled, a process under a login of sshd is a person's; init and kernel threads are the system. The agent does not name the unit, so a service is named by its process.
    /// </summary>
    public static IReadOnlyList<ProcessInfo> Processes(JsonElement body, DateTimeOffset now, Func<int, long, double, IReadOnlyList<double>> track)
    {
        var rows = new Dictionary<int, Row>();
        foreach (var p in Items(body, "processes"))
        {
            var pid = (int)Num(p, "pid");
            if (pid <= 0 || rows.ContainsKey(pid)) continue;
            var name = Str(p, "name");
            rows[pid] = new(pid, Math.Max(0, (int)Num(p, "ppid")), name.Length > 0 ? name : pid.ToString(CultureInfo.InvariantCulture), Str(p, "user"), Str(p, "state"), Math.Max(0, Num(p, "cpu")),
                Math.Max(0, Long(p, "rss")), Math.Max(0, (int)Num(p, "threads")), Long(p, "start"), (int)Num(p, "nice"), Str(p, "cmd"));
        }
        var kids = rows.Values.Where(r => r.Ppid != r.Pid && rows.ContainsKey(r.Ppid)).GroupBy(r => r.Ppid).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Pid).ToList());
        var roots = rows.Values.Where(r => r.Ppid == r.Pid || !rows.ContainsKey(r.Ppid)).OrderBy(r => r.Pid).ToList();
        var result = new List<ProcessInfo>(rows.Count);
        var seen = new HashSet<int>();
        var nowSeconds = now.ToUnixTimeSeconds();

        void Walk(Row r, int depth, Origin inherited, Row? parent)
        {
            if (!seen.Add(r.Pid) || depth > 64) return;
            var origin = OriginOf(r, parent, inherited);
            var up = r.Start > 0 ? (int?)Math.Max(0, (nowSeconds - r.Start) / 60) : null;
            result.Add(new(r.Pid, parent?.Pid ?? 0, depth, r.Name, r.User, StateOf(r.State), origin, Math.Round(r.Cpu, 1), (int)Math.Round(r.Rss / MiB), 0, 0, r.Threads, up, 0, r.Nice,
                r.Cmd.Length > 0 ? r.Cmd : r.Name, track(r.Pid, r.Start, Math.Round(r.Cpu, 1))));
            if (kids.TryGetValue(r.Pid, out var children))
                foreach (var child in children) Walk(child, depth + 1, origin, r);
        }
        foreach (var root in roots) Walk(root, 0, new(OriginKind.System, ""), null);
        return result;
    }

    private static Origin OriginOf(Row r, Row? parent, Origin inherited)
    {
        if (parent is null || r.Pid == 1 || r.Ppid == 2) return new(OriginKind.System, "");
        if (r.Name.StartsWith("containerd-shim", StringComparison.Ordinal)) return new(OriginKind.Container, ContainerId(r.Cmd));
        if (parent.Name is "cron" or "CRON" or "crond") return new(OriginKind.Schedule, "cron");
        if (parent.Name.StartsWith("sshd", StringComparison.Ordinal) && r.User != "root") return new(OriginKind.User, r.User);
        if (parent.Pid == 1) return new(OriginKind.Service, r.Name);
        return inherited;
    }

    /// <summary>The short id (12 characters) after <c>-id</c> on the line of a container's shim; empty when there is none.</summary>
    private static string ContainerId(string cmd)
    {
        var parts = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.IndexOf(parts, "-id");
        return at >= 0 && at + 1 < parts.Length ? parts[at + 1][..Math.Min(12, parts[at + 1].Length)] : "";
    }

    // ---- services --------------------------------------------------------------------------------------------------------------------------------

    /// <summary><c>GET /v1/host/units</c>: a loaded service, its state from the two words of systemd (active and sub). Whether it starts with the machine, how long it ran and its memory are not part of the list: null.</summary>
    public static IReadOnlyList<MachineService> Services(JsonElement body)
    {
        var list = new List<MachineService>();
        foreach (var u in Items(body, "units"))
        {
            var unit = Str(u, "unit");
            if (unit.Length == 0) continue;
            var name = unit.EndsWith(".service", StringComparison.Ordinal) ? unit[..^8] : unit;
            var active = Str(u, "active");
            var sub = Str(u, "sub");
            var state = active == "failed" || sub == "failed" ? ServiceState.Fail : active is "activating" or "reloading" ? ServiceState.Start : active == "active" ? ServiceState.Run : ServiceState.Off;
            list.Add(new(name, state, null, null, null, null, Str(u, "description")));
        }
        return list;
    }

    // ---- updates ---------------------------------------------------------------------------------------------------------------------------------

    private static bool IsKernel(string name) => name.StartsWith("linux-image", StringComparison.Ordinal) || name is "kernel" or "kernel-core" or "linux" || name.StartsWith("pve-kernel", StringComparison.Ordinal) || name.StartsWith("proxmox-kernel", StringComparison.Ordinal);

    /// <summary>The copy a machine can make before an update, from the file system of its root: a snapshot on btrfs or zfs, else only the list of packages is saved; unknown without a reading.</summary>
    public static CopyKind CopyOf(AgentSys? sys) => sys?.Root?.Fs switch { null => CopyKind.Unknown, "btrfs" => CopyKind.Btrfs, "zfs" => CopyKind.Zfs, _ => CopyKind.ListOnly };

    public static long? Free(AgentSys? sys, string mount) => sys?.Disks.FirstOrDefault(d => d.Mount == mount)?.FreeBytes;

    private static HashSet<string> Names(JsonElement body, string name) =>
        Items(body, name).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal);

    /// <summary><c>GET /v1/host/updates</c>. The agent names neither the size nor the source of a package: 0 and empty (the page shows a dash).</summary>
    public static HostUpdates Updates(DoorHost host, HostState state, AgentSys? sys, JsonElement body)
    {
        var packages = new List<PackageUpdate>();
        // `upgrade` holds back what needs a new package and never installs one; a Proxmox machine runs `dist-upgrade`, which keeps only what is on hold
        var proxmox = Bool(body, "proxmox");
        var back = Names(body, "keptBack");
        // the agent's count is of `dist-upgrade`; `upgrade`, which a machine known not to be Proxmox runs, removes nothing: what would need a removal is held back
        var plain = Prop(body, "proxmox", out var px) && px.ValueKind == JsonValueKind.False;
        if (proxmox) back.IntersectWith(Names(body, "held"));
        foreach (var p in Items(body, "packages"))
        {
            var name = Str(p, "name");
            if (name.Length == 0) continue;
            var security = Prop(p, "security", out var s) && s.ValueKind == JsonValueKind.True;
            packages.Add(new(name, Str(p, "from"), Str(p, "to"), security ? PackageKind.Security : IsKernel(name) ? PackageKind.Kernel : PackageKind.Normal, 0, "", IsKernel(name),
                back.Contains(name) || (!proxmox && Bool(p, "new"))));
        }
        var sec = packages.Count(p => p.Kind == PackageKind.Security);
        // an agent that says nothing about its lists tells no age (older agents); one that says null cannot tell when they were read
        var told = Prop(body, "listsAgeSeconds", out var age);
        TimeSpan? listsAge = told && age.ValueKind == JsonValueKind.Number && age.TryGetInt64(out var seconds) ? TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 3_000_000_000)) : null;
        var old = told && (listsAge is null || listsAge > HostUpdates.OldAfter);
        DateTimeOffset? checkedAt = Prop(body, "listsCheckedAt", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out var unix) && unix is > 0 and < 253_402_000_000 ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
        return new(host.Id, host.Name, state, CopyOf(sys), packages.Count, sec, packages.Any(p => p.Kernel && !p.Kept) || sys?.NewKernel is { Length: > 0 }, packages, ListsCheckedAt: checkedAt, ListsOld: old, ListsTold: told, ListsAge: listsAge, Broken: Items(body, "broken").Any(), Removals: plain ? 0 : (int)Math.Clamp(Num(body, "removals"), 0, 100_000),
            RootFree: Free(sys, "/"), BootFree: Free(sys, "/boot"),
            BrokenNames: Items(body, "broken").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList(), Truncated: Bool(body, "truncated"), AuditUnknown: !Bool(body, "brokenKnown"), Guests: proxmox);
    }
}
