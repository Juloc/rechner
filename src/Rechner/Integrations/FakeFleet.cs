using System.Collections.Concurrent;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>
/// The five made-up machines of the first page (setting <c>Fake:Set=fleet</c>, docs/DEVELOPMENT.md) with a made-up history, and its cases: <c>N-M</c> is N things at once and M soon (up to 6 and 4), <c>info</c> only what is good to know.
/// The case comes from the setting <c>Fake:Case</c> or from <c>?case=</c> of the first page. Also the made-up orders (shut down, restart, restart a service): nothing happens to any machine.
/// </summary>
public sealed partial class FakeHosts
{
    public const string Dev = "dev";

    private readonly ConcurrentDictionary<string, DateTimeOffset> _off = new();
    private readonly ConcurrentDictionary<(string Host, string Unit), DateTimeOffset> _restartedUnits = new();
    private readonly ConcurrentQueue<string> _orders = new();

    /// <summary>The orders that reached the made-up machines, oldest first ("poweroff heim", "service heim rsyslog").</summary>
    public IReadOnlyList<string> Orders => [.. _orders];

    /// <summary>How long a made-up restart of a service takes.</summary>
    public static readonly TimeSpan ServiceTakes = TimeSpan.FromSeconds(3);

    private IReadOnlyList<HostSummary> Off(IReadOnlyList<HostSummary> hosts) =>
        [.. hosts.Select(h => _off.TryGetValue(h.Id, out var at) && Elapsed(at) < 3600 ? Down(h) : h)];

    private static HostSummary Down(HostSummary h) =>
        new(h.Id, h.Name, HostState.Down, h.Os, "", 0, 0, 0, 0, 0, 0, 0, 0, 0, false, [], [], HostProblem.Offline);

    public ValueTask<RestartOrder> PowerOff(string? person, string hostId, string jobId, CancellationToken ct)
    {
        if (!Summaries().Any(h => h.Id == hostId && h.Online)) return new(new RestartOrder(OrderResult.Offline));
        _orders.Enqueue("poweroff " + hostId);
        _off[hostId] = time.GetUtcNow();
        return new(new RestartOrder(OrderResult.Taken));
    }

    public ValueTask<RestartOrder> Reboot(string? person, string hostId, string jobId, CancellationToken ct)
    {
        if (!Summaries().Any(h => h.Id == hostId && h.Online)) return new(new RestartOrder(OrderResult.Offline));
        _orders.Enqueue("reboot " + hostId);
        return new(new RestartOrder(OrderResult.Taken));
    }

    public async ValueTask<RestartOrder> RestartService(string? person, string hostId, string unit, string jobId, CancellationToken ct)
    {
        _orders.Enqueue("service " + hostId + " " + unit);
        await Task.Delay(ServiceTakes, CancellationToken.None);
        _restartedUnits[(hostId, unit)] = time.GetUtcNow();
        return new(OrderResult.Taken);
    }

    /// <summary>The case of a waiting kernel: a home server whose two kernel packages `upgrade` holds back, a container on it, a Proxmox host that needs a restart and a full disk.</summary>
    public const string KernelCase = "kernel";

    // the last case asked for in the address is the one of every page from then on, so the updates page and the questions show it too
    private volatile string? _asked;
    private string? CaseNow => _asked ?? set?.Case;
    private bool KernelWaiting => set?.Fleet == true && CaseNow == KernelCase;

    IReadOnlyList<MachineFacts>? IHostSource.MadeUpFacts(string? name) => MadeUpFacts(name);

    public IReadOnlyList<MachineFacts>? MadeUpFacts(string? name)
    {
        if (set?.Fleet != true) return null;
        var packages = Packages().ToDictionary(p => p.HostId);
        if (name is not null) _asked = name;
        return [.. MadeUp(CaseNow).Select(m =>
        {
            var host = Off([m.Host])[0];
            var waiting = packages.GetValueOrDefault(host.Id);
            return (m with { Host = host, Order = waiting is null ? null : SystemRunRules.Order(waiting, host.NeedsReboot) }).Holding(host.Online ? waiting : null);
        })];
    }

    private static (int Now, int Soon) Counts(string? name) =>
        name?.Split('-') is [var a, var b] && int.TryParse(a, out var now) && int.TryParse(b, out var soon) ? (now, soon) : name is "info" or KernelCase ? (0, 0) : (2, 2);

    private List<MachineFacts> MadeUp(string? name)
    {
        var (now, soon) = Counts(name);
        var at = time.GetUtcNow();
        var waiting = Packages().ToDictionary(p => p.HostId);
        var today = DateOnly.FromDateTime(at.UtcDateTime);
        var result = new List<MachineFacts>();
        var kernel = name == KernelCase;
        foreach (var (id, label, os, days, mem, disks) in new (string, string, string, int, double, DiskUse[])[]
        {
            (Heim, "Homeserver", "Debian 13", 41, 32, [new("/", 480, 212), kernel ? new("/mnt/sandisk-dev", 480, 438) : new("/backup", 120, now >= 1 ? 116.4 : 48)]),
            (Pve, "Proxmox", "Proxmox VE", 88, 64, [new("/", 2000, 740)]),
            (Dev, "Entwicklung", "Debian 13", 18, 21, [new("/", 160, 96)]),
            (Werk, "Werkstatt", "Debian 12", 120, 4, [new("/", 64, soon >= 4 ? 58.4 : 31)]),
            (Win, "Büro-PC", "Windows 11", 0, 0, []),
        })
        {
            if (id == Win || id == Dev && now >= 3)
            {
                var gone = id == Dev;
                var last = at - (gone ? TimeSpan.FromMinutes(12) : TimeSpan.FromDays(2));
                result.Add(new(new(id, label, HostState.Down, os, "", 0, 0, 0, 0, 0, 0, 0, 0, 0, false, [], [], HostProblem.Offline),
                    new([], at.AddDays(-6), last, gone ? 0.99 : 0.2, []), [], 0, 0));
                continue;
            }
            var busy = id == Pve && soon >= 2;
            var full = id == Werk && soon >= 3;
            var hot = id == Pve && now >= 4;
            var recent = Enumerable.Range(0, 60).Select(i =>
            {
                var minute = Minute - 59 + i;
                var s = SampleAt(id, minute)!;
                var cpu = id == Pve ? busy && i >= 20 ? 94 : Math.Min(s.Cpu, 41) : Math.Min(s.Cpu, 74);
                var used = full && i >= 35 ? 93 : Math.Min(s.Mem, 84);
                return new Moment(DateTimeOffset.FromUnixTimeSeconds(at.ToUnixTimeSeconds() / 60 * 60).AddMinutes(i - 59), cpu, used, hot && i >= 50 ? 91 : Math.Min(s.Temp ?? 50, 80), s.NetIn + s.NetOut);
            }).ToList();
            var last1 = recent[^1];
            var security = id == Heim && now >= 2 ? waiting.GetValueOrDefault(id)?.Security ?? 0 : 0;
            var open = waiting.GetValueOrDefault(id)?.Packages.Count ?? 0;
            var restarted = _restarts.TryGetValue(id, out var r) && Elapsed(r.At) < 3600;
            var net = SampleAt(id, Minute)!;
            var reboot = kernel ? id == Pve : id == Heim && soon >= 1 && !restarted;
            var host = new HostSummary(id, label, HostState.On, os, "6.12.5", id == Pve ? 16 : 4, mem, Math.Round(mem * last1.Mem / 100, 1),
                disks[0].TotalGb, disks[0].FreeGb, days, last1.Cpu, open, security, reboot,
                [.. recent.TakeLast(40).Select(x => x.Cpu)], [.. recent.TakeLast(40).Select(x => x.Mem)], Docker: id == Heim)
            {
                Shutdown = ShutdownRules.Known(os, false, id == Heim, kernel && id == Dev), Disks = disks, NetIn = net.NetIn, NetOut = net.NetOut, NewKernel = reboot,
                KernelWaits = waiting.GetValueOrDefault(id)?.Packages.Any(p => p.Kernel) == true, Container = kernel && id == Dev,
                // the container runs the same start of the kernel as the home server
                Boot = new(id == Dev && kernel ? "boot-" + Heim : "boot-" + id, at.AddDays(-days), "6.12.5", 4, 32_000_000_000),
            };
            IReadOnlyList<FailedService> failed = id == Heim && now >= 5
                ? [.. new[] { "rsyslog", "smartd" }.Take(now >= 6 ? 2 : 1).Where(u => !_restartedUnits.ContainsKey((id, u))).Select(u => new FailedService(u, "svc.desc." + u, null))]
                : [];
            result.Add(new(host, new(recent, at.AddDays(-6), at, 0.99, Days(disks, today)), failed, open, security, id == Pve ? "kvm 104" : null));
        }
        var linked = ContainerRules.Link([.. result.Select(m => m.Host)]);
        return [.. result.Select((m, i) => m with { Host = linked[i] })];
    }

    // a year by month, and for the disk that fills the last days, so it is full in two
    private static List<DiskDay> Days(IReadOnlyList<DiskUse> disks, DateOnly today)
    {
        var rows = new List<DiskDay>();
        foreach (var disk in disks)
        {
            for (var month = 11; month >= 1; month--)
                rows.Add(new(disk.Mount, today.AddMonths(-month), Math.Round(disk.UsedGb * (1 - 0.05 * month), 1), disk.TotalGb));
            var fills = disk.Mount == "/backup" && disk.Percent > 90;          // 1.8 GB a day: full in two
            for (var day = 4; day >= 0; day--) rows.Add(new(disk.Mount, today.AddDays(-day), Math.Round(disk.UsedGb - (fills ? 1.8 * day : 0), 1), disk.TotalGb));
        }
        return rows;
    }

    private static IReadOnlyList<HostUpdates> FleetPackages(List<PackageUpdate> heim, Func<string, string, string, PackageKind, int, string, PackageUpdate> make, DateTimeOffset read, bool kernel)
    {
        // the home server without the docker package, so its update starts without a further question
        var all = heim.Where(p => !p.Name.StartsWith("docker", StringComparison.Ordinal)).Append(make("zip", "3.0-14", "3.0-15", PackageKind.Normal, 210, "debian")).ToList();
        // the real case of a waiting kernel: the meta package and the new kernel it brings, both security, both held back by `upgrade`
        if (kernel)
            all =
            [
                make("linux-image-amd64", "6.12.5-1", "6.12.119-1", PackageKind.Security, 2, "debian-security") with { Kernel = true, Kept = true },
                make("linux-image-6.12.119-amd64", "", "6.12.119-1", PackageKind.Security, 158_401, "debian-security") with { Kernel = true, Kept = true },
            ];
        List<PackageUpdate> dev = [make("git", "2.47.2-1", "2.47.3-1", PackageKind.Normal, 8900, "debian"), make("vim", "9.1.1230-1", "9.1.1250-1", PackageKind.Normal, 1700, "debian")];
        return
        [
            new(Heim, "Homeserver", HostState.On, CopyKind.Btrfs, all.Count, all.Count(p => p.Kind == PackageKind.Security), true, all, ListsCheckedAt: read),
            new(Pve, "Proxmox", HostState.On, CopyKind.Zfs, 0, 0, false, [], ListsCheckedAt: read, Guests: true),
            new(Dev, "Entwicklung", HostState.On, CopyKind.ListOnly, dev.Count, 0, false, dev, ListsCheckedAt: read),
            new(Werk, "Werkstatt", HostState.On, CopyKind.ListOnly, 0, 0, false, [], ListsCheckedAt: read),
            new(Win, "Büro-PC", HostState.On, CopyKind.Unknown, 0, 0, false, [], ListsCheckedAt: read),
        ];
    }
}
