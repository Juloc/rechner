using System.Collections.Concurrent;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>
/// Four made-up machines with the numbers of the agreed mockup, used in development, in the tests, in the walkthrough and until the link to JulOS exists. The values move a little with the time, but only from one
/// minute to the next and only by a function of the minute, so the same minute always gives the same numbers and a test is stable. Nothing here is a real machine (SEC-06).
/// </summary>
public sealed partial class FakeHosts(TimeProvider time, FakeSet? set = null) : IHostSource
{
    public const string Heim = "heim", Werk = "werk", Pve = "pve", Win = "win";
    private const int Points = 60;

    // the step the numbers follow: a minute, or 5 seconds for the set that moves
    private long Minute => time.GetUtcNow().ToUnixTimeSeconds() / (set?.Moves == true ? 5 : 60);

    /// <summary>A value between -1 and 1 that depends only on the seed and the step (a small integer hash).</summary>
    internal static double Noise(int seed, long step)
    {
        var x = unchecked((ulong)(step * 2654435761L + seed * 40503L) + 0x9E3779B97F4A7C15UL);
        x ^= x >> 29; x *= 0xBF58476D1CE4E5B9UL; x ^= x >> 32;
        return (x % 20001) / 10000.0 - 1;
    }

    /// <summary>The last <see cref="Points"/> values around <paramref name="level"/>, ending with this minute; the same minute gives the same list.</summary>
    internal static double[] Series(int seed, long minute, double level, double swing, double lo = 1, double hi = 100)
    {
        var v = new double[Points];
        for (var i = 0; i < Points; i++) v[i] = Math.Round(Math.Clamp(level + swing * Noise(seed, minute - Points + 1 + i), lo, hi), 1);
        return v;
    }

    // ---- the history -----------------------------------------------------------------------------------------------------------------------------

    /// <summary>What a machine is like on average: the level and the swing of its load and memory (per cent), its disk and network rates (MB/s) and its temperature.</summary>
    private sealed record Profile(int Seed, double Cpu, double CpuSwing, double Mem, double MemSwing, double Disk, double Net, double Temp);

    private static Profile? ProfileOf(string id) => id switch
    {
        Heim => new(100, 23, 14, 28.4, 3, 16, 2.1, 54),
        Werk => new(200, 6, 5, 85, 3, 3, 0.4, 47),
        Pve => new(300, 90, 7, 79.7, 4, 33, 6.3, 78),
        Dev => new(500, 38, 20, 68, 4, 6, 1.2, 51),
        _ => null,
    };

    /// <summary>
    /// The reading of a machine at one minute, a function of the minute alone: a day that rises in the afternoon, slow waves, a little noise and now and then a quarter of an hour of more load. The same function gives the live curves,
    /// the numbers of the tiles and (in the walkthrough's seed) the shape of the history, so a curve and the number beside it agree. Null for a machine that does not exist or is off.
    /// </summary>
    public static Sample? SampleAt(string hostId, long minute)
    {
        if (ProfileOf(hostId) is not { } p) return null;
        var day = Math.Sin(2 * Math.PI * ((minute % 1440) - 540) / 1440.0);          // highest at 15:00 UTC
        double Wave(int salt, int every) => Noise(p.Seed + salt, minute / every);
        var spike = Wave(2, 20) > 0.88 ? 2.5 : 0;
        var cpu = Math.Clamp(p.Cpu + p.CpuSwing * (0.5 * day + 0.3 * Wave(1, 30) + 0.2 * Noise(p.Seed, minute) + spike), 0.5, 100);
        var mem = Math.Clamp(p.Mem + p.MemSwing * (0.6 * Math.Sin(2 * Math.PI * minute / (3 * 1440.0)) + 0.3 * Wave(3, 60) + 0.1 * Noise(p.Seed + 4, minute)), 1, 99);
        var busy = 0.55 + 0.35 * day + 0.2 * Wave(5, 10) + (Wave(6, 15) > 0.85 ? 1.2 : 0);       // the disk and the network follow the day
        var disk = Math.Max(0.1, p.Disk * busy);
        var net = Math.Max(0.05, p.Net * busy);
        var temp = Math.Clamp(p.Temp + 0.12 * (cpu - p.Cpu) + 1.5 * Noise(p.Seed + 7, minute / 3), 20, 100);
        double R(double v) => Math.Round(v, 2);
        var read = 0.6 + 0.15 * Noise(p.Seed + 8, minute / 5);
        var inShare = 0.66 + 0.1 * Noise(p.Seed + 9, minute / 5);
        return new(hostId, DateTimeOffset.FromUnixTimeSeconds(minute * 60), 1, R(cpu), R(mem), R(disk * read), R(disk * (1 - read)), R(net * inShare), R(net * (1 - inShare)), R(temp));
    }

    public ValueTask<Sample?> Sample(string? person, string hostId) => new(SampleAt(hostId, Minute));

    private double[] Last(string hostId, Func<Sample, double> pick) => Enumerable.Range(0, Points).Select(i => pick(SampleAt(hostId, Minute - Points + 1 + i)!)).ToArray();

    public int UpdatesOpen(string? person) => Packages().Count(h => h.Packages.Count > 0);

    // ---- the machines ---------------------------------------------------------------------------------------------------------------------------

    public ValueTask<HostReading<HostSummary>> Hosts(string? person) => new(HostReading<HostSummary>.Of(Summaries()));

    private IReadOnlyList<HostSummary> Summaries() => Off(set?.Fleet == true ? [.. MadeUp(CaseNow).Select(m => m.Host)] : Four());

    private IReadOnlyList<HostSummary> Four()
    {
        double Cpu(string id) => SampleAt(id, Minute)!.Cpu;
        double Used(string id, double total) => Math.Round(total * SampleAt(id, Minute)!.Mem / 100, 1);
        return
        [
            With(new(Heim, "Home server", HostState.On, "Debian 13", "6.12.5", 8, 32, Used(Heim, 32), 480, 268, 41, Cpu(Heim), Installed(Heim) ? 0 : 14, Installed(Heim) ? 0 : 2, Rebooting(Heim), Last(Heim, s => s.Cpu), Last(Heim, s => s.Mem), Docker: true),
                new DiskUse("/", 480, 212), new DiskUse("/backup", 2000, 1860)),
            With(new(Werk, "Workshop", HostState.On, "Debian 12", "6.1.115", 4, 4, Used(Werk, 4), 240, 94, 12, Cpu(Werk), Installed(Werk) ? 0 : 2, Installed(Werk) ? 0 : 1, false, Last(Werk, s => s.Cpu), Last(Werk, s => s.Mem)),
                new DiskUse("/", 240, 146)),
            With(new(Pve, "Proxmox", HostState.On, "Proxmox VE", "6.8.12", 16, 64, Used(Pve, 64), 2000, 1260, 88, Cpu(Pve), 0, 0, false, Last(Pve, s => s.Cpu), Last(Pve, s => s.Mem)),
                new DiskUse("/", 2000, 740), new DiskUse("/tank", 4000, 2560)),
            new(Win, "Windows PC", HostState.Down, "Windows 11", "", 0, 0, 0, 0, 0, 0, 0, 0, 0, false, [], []),
        ];
    }

    private HostSummary With(HostSummary host, params DiskUse[] disks)
    {
        var now = SampleAt(host.Id, Minute)!;
        return host with { Disks = disks, NetIn = now.NetIn, NetOut = now.NetOut, Shutdown = ShutdownRules.Known(host.Os, false, host.Docker) };
    }

    // the machines of the agreed design of the updates pages: the home server with docker, an office PC with two Windows updates and a laptop with nothing (the ids are the made-up machines' own, so their install and refresh work as elsewhere)
    public ValueTask<HostReading<HostSummary>> UpdateHosts(string? person)
    {
        var all = Summaries();
        // the case of a waiting kernel shows its machines on the updates page too
        if (KernelWaiting) return new(HostReading<HostSummary>.Of(all));
        var office = all.First(h => h.Id == Werk);
        var laptop = all.First(h => h.Id == Win);
        if (set?.Big == true) return new(HostReading<HostSummary>.Of(FakeBigSet.Machines(all)));
        return new(HostReading<HostSummary>.Of(
        [
            all.First(h => h.Id == Heim),
            office with { Name = "Office PC", Os = "Windows 11" },
            laptop with { Name = "Laptop", State = HostState.On },
        ]));
    }

    public async ValueTask<PerformanceData?> Performance(string? person, string hostId)
    {
        var host = (await Hosts(person)).Rows.FirstOrDefault(h => h.Id == hostId);
        if (host is null) return null;
        if (!host.Online) return new(host, [], [], [], new Dictionary<string, IReadOnlyList<Fact>>());
        var m = Minute;
        var seed = HostSeed(hostId);
        // per machine: the disk that fills, the network and the temperature (the first machine is the one of the mockup)
        var (diskDev, diskLoad, diskPct, bakDev, bakPct, net, temp) = hostId switch
        {
            Heim => ("nvme0 (/)", 14.0, 44.0, "sdb (/backup)", 93.0, 2.1, 54.0),
            Werk => ("sda (/)", 3.0, 61.0, "", 0.0, 0.4, 47.0),
            _ => ("nvme0 (/)", 31.0, 37.0, "sdb (/tank)", 64.0, 6.3, 78.0),
        };
        // disk, network and temperature are what the history holds for this minute, so the tile and its curve agree
        var now = SampleAt(hostId, m)!;
        diskLoad = Math.Round(now.DiskRead + now.DiskWrite, 1);
        net = Math.Round(now.NetIn + now.NetOut, 1);
        temp = Math.Round(now.Temp!.Value, 0);
        List<PerfTile> tiles =
        [
            new("cpu", Metric.Cpu, null, host.Cpu, 3.4, 0, host.Cpu >= 90, host.CpuSeries),
            new("mem", Metric.Memory, null, host.MemUsedGb, host.MemTotalGb, 0, host.MemPercent >= 85, host.MemSeries),
            new("disk0", Metric.Disk, diskDev, diskLoad, diskPct, 0, false, Last(hostId, x => x.DiskRead + x.DiskWrite)),
        ];
        if (bakDev.Length > 0) tiles.Add(new("disk1", Metric.Disk, bakDev, 2, bakPct, 0, bakPct >= 90, Series(seed + 2, m, 2, 1.2, 0.1, 50)));
        tiles.Add(new("net", Metric.Network, "eth0", net, now.NetIn, now.NetOut, false, Last(hostId, x => x.NetIn + x.NetOut)));
        tiles.Add(new("temp", Metric.Temperature, null, temp, 1240, 0, temp >= 75, Last(hostId, x => x.Temp!.Value)));

        var cores = Enumerable.Range(0, host.Cores).Select(i =>
        {
            var level = Math.Clamp(host.Cpu * (0.4 + 1.2 * ((i * 5 + seed) % 9) / 8.0), 2, 98);
            return new CoreLoad(i + 1, Math.Round(level + 3 * Noise(seed + i, m), 0), Series(seed + 10 + i, m, level, 10));
        }).ToList();
        var procs = (await Processes(person, hostId)).Rows;
        var top = procs.OrderByDescending(p => p.Cpu).ThenBy(p => p.Name).Take(5).Select(p => new Consumer(p.Name, p.Pid, p.Cpu)).ToList();
        var cpu = host.Cpu;
        var facts = new Dictionary<string, IReadOnlyList<Fact>>
        {
            ["cpu"] = [new("fact.load", FactKind.Percent, cpu, Big: true), new("fact.clock", FactKind.Ghz, 3.4, Big: true), new("fact.processes", FactKind.Count, procs.Count), new("fact.threads", FactKind.Count, procs.Sum(p => p.Threads)),
                new("fact.loadavg", FactKind.Triple, 0.8, 0.9, 0.7), new("fact.iowait", FactKind.Percent, 0.4), new("fact.cores", FactKind.Count, host.Cores), new("fact.uptime", FactKind.Days, host.UptimeDays)],
            ["mem"] = [new("fact.used", FactKind.MemPair, host.MemUsedGb, host.MemTotalGb, Big: true), new("fact.share", FactKind.Percent, host.MemPercent, Big: true), new("fact.cache", FactKind.Gb, host.MemTotalGb * 0.18), new("fact.free", FactKind.Gb, host.MemTotalGb - host.MemUsedGb)],
            ["disk0"] = [new("fact.rate", FactKind.Mbs, diskLoad, Big: true), new("fact.filled", FactKind.Percent, diskPct, Big: true), new("fact.free", FactKind.Gb, host.DiskFreeGb), new("fact.size", FactKind.Gb, host.DiskTotalGb)],
            ["disk1"] = [new("fact.rate", FactKind.Mbs, 2, Big: true), new("fact.filled", FactKind.Percent, bakPct, Big: true)],
            ["net"] = [new("fact.rate", FactKind.Mbs, net, Big: true), new("fact.down", FactKind.Mbs, now.NetIn), new("fact.up", FactKind.Mbs, now.NetOut)],
            ["temp"] = [new("fact.temp", FactKind.Celsius, temp, Big: true), new("fact.fan", FactKind.Rpm, 1240, Big: true)],
        };
        return new(host, tiles, cores, top, facts);
    }

    private static int HostSeed(string id) => id switch { Heim => 100, Werk => 200, Pve => 300, _ => 400 };

    // ---- processes ------------------------------------------------------------------------------------------------------------------------------

    private const int Day = 1440;

    public ValueTask<HostReading<ProcessInfo>> Processes(string? person, string hostId)
    {
        var m = Minute;
        var seed = HostSeed(hostId);
        var rows = new List<ProcessInfo>();
        var stack = new List<int>();
        void P(int depth, string name, int pid, string user, ProcState state, OriginKind kind, string origin, double cpu, int ram, double r, double w, int threads, int? up, string? cmd = null)
        {
            while (stack.Count > depth) stack.RemoveAt(stack.Count - 1);
            var parent = depth == 0 ? 0 : stack[depth - 1];
            stack.Add(pid);
            var live = cpu > 0 ? Math.Round(Math.Max(0.1, cpu + cpu * 0.15 * Noise(seed + pid, m)), 1) : 0;
            rows.Add(new(pid, parent, depth, name, user, state, new(kind, origin), live, ram, r, w, threads, up, pid % 400 + 3, 0, cmd ?? name,
                Series(seed + pid, m, Math.Max(live, 0.5), Math.Max(live * 0.4, 0.3), 0, 100)));
        }
        switch (hostId)
        {
            case Heim:
                P(0, "systemd", 1, "root", ProcState.Run, OriginKind.System, "", 0.0, 12, 0, 0, 1, 41 * Day, "/sbin/init");
                P(1, "dockerd", 3302, "root", ProcState.Run, OriginKind.Service, "docker.service", 2.0, 240, 2, 9, 24, 41 * Day, "/usr/bin/dockerd -H fd://");
                P(2, "containerd-shim (julos)", 3410, "root", ProcState.Run, OriginKind.Container, "julos", 0.0, 14, 0, 0, 11, 3 * Day);
                P(3, "dotnet JulOS", 2210, "julos", ProcState.Run, OriginKind.Container, "julos", 8.4, 612, 12, 40, 38, 3 * Day, "dotnet JulOS.dll --urls http://+:8080");
                P(2, "containerd-shim (db)", 3412, "root", ProcState.Run, OriginKind.Container, "postgres", 0.0, 13, 0, 0, 10, 14 * Day);
                P(3, "postgres", 1840, "postgres", ProcState.Run, OriginKind.Container, "postgres", 5.1, 1229, 3072, 900, 12, 14 * Day, "postgres -c config_file=/etc/postgresql/postgresql.conf");
                P(1, "sshd", 801, "root", ProcState.Sleep, OriginKind.Service, "ssh.service", 0.1, 9, 0, 0, 1, 41 * Day, "sshd: /usr/sbin/sshd -D");
                P(2, "bash", 4100, "juloc", ProcState.Sleep, OriginKind.User, "juloc", 0.0, 6, 0, 0, 1, 120, "-bash");
                P(3, "node (dev)", 4122, "juloc", ProcState.Run, OriginKind.User, "juloc", 1.4, 310, 80, 4, 11, 120, "node dev-server.js");
                P(1, "caddy", 912, "caddy", ProcState.Run, OriginKind.Container, "proxy", 0.9, 88, 1, 30, 9, 14 * Day, "caddy run --config /etc/caddy/Caddyfile");
                P(1, "rsyslogd", 702, "syslog", ProcState.Zombie, OriginKind.Service, "rsyslog.service", 0.0, 0, 0, 0, 0, null);
                P(1, "cron", 655, "root", ProcState.Sleep, OriginKind.Service, "cron.service", 0.0, 3, 0, 0, 1, 41 * Day, "/usr/sbin/cron -f");
                P(2, "backup-job", 9981, "root", ProcState.Hang, OriginKind.Schedule, "cron", 0.0, 54, 0, 0, 2, 3 * Day, "/usr/local/bin/backup-job --to /backup");
                P(1, "systemd-journald", 410, "root", ProcState.Sleep, OriginKind.Service, "systemd-journald", 0.0, 46, 0, 120, 1, 41 * Day);
                P(1, "Xorg", 1204, "root", ProcState.Sleep, OriginKind.Service, "gdm.service", 0.7, 142, 0, 0, 6, 41 * Day);
                // the set that moves: a short job at the top of the load, 15 seconds there and 15 seconds gone, each time a new one
                if (set?.Moves == true && m / 3 % 2 == 0) P(1, "thumbnails", 20000 + (int)(m / 6 % 1000), "media", ProcState.Run, OriginKind.Schedule, "cron", 31.0, 96, 4, 2, 4, 0, "/usr/local/bin/thumbnails");
                break;
            case Werk:
                P(0, "systemd", 1, "root", ProcState.Run, OriginKind.System, "", 0.0, 9, 0, 0, 1, 12 * Day, "/sbin/init");
                P(1, "sshd", 640, "root", ProcState.Sleep, OriginKind.Service, "ssh.service", 0.1, 7, 0, 0, 1, 12 * Day);
                P(1, "nginx", 702, "www-data", ProcState.Run, OriginKind.Service, "nginx.service", 1.2, 64, 1, 4, 5, 12 * Day, "nginx: master process /usr/sbin/nginx");
                P(1, "php-fpm", 733, "www-data", ProcState.Run, OriginKind.Service, "php8.2-fpm.service", 2.8, 312, 2, 1, 8, 12 * Day);
                P(1, "mariadbd", 811, "mysql", ProcState.Run, OriginKind.Service, "mariadb.service", 1.6, 540, 40, 22, 14, 12 * Day);
                P(1, "cron", 590, "root", ProcState.Sleep, OriginKind.Service, "cron.service", 0.0, 3, 0, 0, 1, 12 * Day);
                P(1, "systemd-timesyncd", 402, "systemd-timesync", ProcState.Sleep, OriginKind.Service, "systemd-timesyncd.service", 0.0, 2, 0, 0, 2, 12 * Day);
                break;
            case Pve:
                P(0, "systemd", 1, "root", ProcState.Run, OriginKind.System, "", 0.0, 14, 0, 0, 1, 88 * Day, "/sbin/init");
                P(1, "pve-cluster", 1120, "root", ProcState.Run, OriginKind.Service, "pve-cluster.service", 0.4, 62, 0, 4, 9, 88 * Day);
                P(1, "pvedaemon", 1210, "root", ProcState.Run, OriginKind.Service, "pvedaemon.service", 0.3, 118, 0, 0, 1, 88 * Day);
                P(1, "pveproxy", 1260, "www-data", ProcState.Run, OriginKind.Service, "pveproxy.service", 0.2, 130, 0, 0, 1, 88 * Day);
                P(1, "kvm 104", 5104, "root", ProcState.Run, OriginKind.Service, "104.scope", 71.0, 8192, 120, 80, 14, 40, "/usr/bin/kvm -id 104 -name windows-test");
                P(1, "kvm 101", 5101, "root", ProcState.Run, OriginKind.Service, "101.scope", 9.2, 4096, 20, 18, 9, 30 * Day, "/usr/bin/kvm -id 101 -name web-vm");
                P(1, "kvm 102", 5102, "root", ProcState.Run, OriginKind.Service, "102.scope", 6.1, 6144, 14, 10, 11, 30 * Day, "/usr/bin/kvm -id 102 -name db-vm");
                P(1, "sshd", 800, "root", ProcState.Sleep, OriginKind.Service, "ssh.service", 0.0, 9, 0, 0, 1, 88 * Day);
                P(1, "cron", 650, "root", ProcState.Sleep, OriginKind.Service, "cron.service", 0.0, 3, 0, 0, 1, 88 * Day);
                break;
        }
        return new(HostReading<ProcessInfo>.Of(rows, complete: true));
    }

    // ---- services -------------------------------------------------------------------------------------------------------------------------------

    public ValueTask<HostReading<MachineService>> Services(string? person, string hostId) => new(HostReading<MachineService>.Of(ServiceList(hostId)));

    public IReadOnlyList<MachineService>? ServicesKnown(string? person, string hostId) => ServiceList(hostId);

    private IReadOnlyList<MachineService> ServiceList(string hostId)
    {
        MachineService S(string n, ServiceState st, bool boot, int? up, int? ram) => new(n, st, boot, up, ram, "svc.desc." + n.Replace('.', '_'));
        IReadOnlyList<MachineService> list = hostId switch
        {
            Heim =>
            [
                S("docker", ServiceState.Run, true, 41 * Day, 240), S("ssh", ServiceState.Run, true, 41 * Day, 9), S("rsyslog", ServiceState.Fail, true, null, null), S("cron", ServiceState.Run, true, 41 * Day, 3),
                S("containerd", ServiceState.Run, true, 41 * Day, 96), S("gdm", ServiceState.Run, true, 41 * Day, 142), S("smartd", ServiceState.Run, true, 41 * Day, 4),
                S("unattended-upgrades", ServiceState.Off, false, null, null), S("nfs-server", ServiceState.Off, false, null, null), S("systemd-timesyncd", ServiceState.Run, true, 41 * Day, 2),
                S("bluetooth", ServiceState.Off, false, null, null), S("wpa_supplicant", ServiceState.Start, true, 0, 5),
            ],
            Werk =>
            [
                S("ssh", ServiceState.Run, true, 12 * Day, 7), S("nginx", ServiceState.Run, true, 12 * Day, 64), S("php8.2-fpm", ServiceState.Run, true, 12 * Day, 312), S("mariadb", ServiceState.Run, true, 12 * Day, 540),
                S("cron", ServiceState.Run, true, 12 * Day, 3), S("systemd-timesyncd", ServiceState.Run, true, 12 * Day, 2), S("bluetooth", ServiceState.Off, false, null, null),
            ],
            Pve =>
            [
                S("pve-cluster", ServiceState.Run, true, 88 * Day, 62), S("pvedaemon", ServiceState.Run, true, 88 * Day, 118), S("pveproxy", ServiceState.Run, true, 88 * Day, 130), S("ssh", ServiceState.Run, true, 88 * Day, 9),
                S("cron", ServiceState.Run, true, 88 * Day, 3), S("smartd", ServiceState.Run, true, 88 * Day, 4), S("nfs-server", ServiceState.Off, false, null, null),
            ],
            _ => [],
        };
        return [.. list.Select(x => _restartedUnits.ContainsKey((hostId, x.Name)) ? x with { State = ServiceState.Run, UptimeMinutes = 0 } : x)];
    }

    // ---- updates --------------------------------------------------------------------------------------------------------------------------------

    /// <summary>How long a made-up install takes.</summary>
    public const int InstallSeconds = 25;

    // made-up installs: what was ordered per machine; nothing is installed anywhere
    private readonly ConcurrentDictionary<string, (string Job, DateTimeOffset At, int Total, bool Restart)> _installs = new();

    public async ValueTask<HostUpdates?> ReadPackages(string? person, string hostId) => (await Updates(person)).FirstOrDefault(h => h.HostId == hostId);

    public ValueTask<OrderResult> RefreshLists(string? person, string hostId, CancellationToken ct) => new(Summaries().Any(h => h.Id == hostId && h.Online) ? OrderResult.Taken : OrderResult.Offline);

    public async ValueTask<OrderResult> InstallAll(string? person, string hostId, string jobId, CancellationToken ct)
    {
        if (await ReadPackages(person, hostId) is not { } host) return OrderResult.Refused;
        if (host.State == HostState.Down) return OrderResult.Offline;
        if (_installs.TryGetValue(hostId, out var last) && Elapsed(last.At) < InstallSeconds) return OrderResult.Busy;
        _installs[hostId] = (jobId, time.GetUtcNow(), host.Packages.Count, host.Kernel);
        return OrderResult.Taken;
    }

    // the made-up machines are never half set up: there is nothing to repair
    public ValueTask<OrderResult> Repair(string? person, string hostId, string jobId, CancellationToken ct) => new(OrderResult.Refused);

    // ---- restarts -------------------------------------------------------------------------------------------------------------------------------

    /// <summary>How long a made-up restart takes.</summary>
    public const int RestartSeconds = 8;

    // made-up restarts: what was ordered per machine; nothing restarts anywhere
    private readonly ConcurrentDictionary<string, (string Job, DateTimeOffset At, bool Kernel, bool Repair)> _restarts = new();

    // the machines that wait for a restart: the home server (its way back heals one container), and in the big set the one in the workshop (one stays away)
    private bool Waits(string hostId) => hostId == Heim || set?.Big == true && hostId == FakeBigSet.Old;

    public ValueTask<RestartReading?> ReadRestart(string? person, string hostId, CancellationToken ct)
    {
        var known = Summaries().Any(h => h.Id == hostId) || set?.Big == true && hostId == FakeBigSet.Old;
        if (!known) return new((RestartReading?)null);
        var restarted = _restarts.TryGetValue(hostId, out var r);
        var elapsed = restarted ? Elapsed(r.At) : 0;
        var kernel = hostId == Heim ? "6.12.119" : null;
        RestartReading reading = new(Needed: Waits(hostId), NewKernel: Waits(hostId) ? kernel : null, KernelWaits: Waits(hostId) && hostId == Heim, CanReboot: true, CanUpdate: true);
        // the real case: nothing is in yet, the kernel only waits
        if (KernelWaiting && hostId == Heim) reading = reading with { Needed = false, NewKernel = null };
        if (restarted && elapsed < 3600)
        {
            var caddy = new[] { new RestartItem("Caddy", "address") };
            var missing = !r.Repair && hostId == FakeBigSet.Old;
            var phase = elapsed >= RestartSeconds ? missing ? RestartPhases.Partial : RestartPhases.Done
                : elapsed >= RestartSeconds - 3 || r.Repair ? RestartPhases.Returning
                : r.Kernel && elapsed < 2 ? RestartPhases.Installing : RestartPhases.Restarting;
            reading = reading with { Needed = false, NewKernel = null, KernelWaits = false, Phase = phase, Job = r.Job };
            if (phase == RestartPhases.Done) reading = reading with { Fixed = hostId == Heim || r.Repair ? caddy : [] };
            if (phase == RestartPhases.Partial) reading = reading with { Missing = [new RestartItem("Caddy", "stops")] };
            // the machine is off for a moment
            if (!r.Repair && elapsed >= 3 && elapsed < RestartSeconds - 3) reading = new(HostProblem.Offline);
        }
        return new(reading);
    }

    public async ValueTask<RestartOrder> Restart(string? person, string hostId, string jobId, bool kernel, CancellationToken ct)
    {
        if (await ReadRestart(person, hostId, ct) is not { } now) return new(OrderResult.Refused);
        if (now.Problem != HostProblem.None) return new(OrderResult.Offline);
        if (!Waits(hostId)) return new(OrderResult.Refused);
        _restarts[hostId] = (jobId, time.GetUtcNow(), kernel, false);
        return new(OrderResult.Taken);
    }

    public ValueTask<RestartOrder> RepairRestart(string? person, string hostId, string jobId, CancellationToken ct)
    {
        if (!_restarts.ContainsKey(hostId)) return new(new RestartOrder(OrderResult.Refused));
        _restarts[hostId] = (jobId, time.GetUtcNow(), false, true);
        return new(new RestartOrder(OrderResult.Taken));
    }

    private int Elapsed(DateTimeOffset at) => (int)Math.Max(0, (time.GetUtcNow() - at).TotalSeconds);

    public ValueTask<HostReading<AgentJob>> Jobs(string? person, string hostId, CancellationToken ct)
    {
        if (!_installs.TryGetValue(hostId, out var i)) return new(HostReading<AgentJob>.Of([]));
        var elapsed = Elapsed(i.At);
        var over = elapsed >= InstallSeconds;
        var done = over ? i.Total : i.Total * elapsed / InstallSeconds;
        return new(HostReading<AgentJob>.Of([new(i.Job, "updates.install", over ? "done" : "running", done, i.Total, null, over ? i.Restart : null, false)]));
    }

    // a finished install: the machine has nothing to update for an hour, then the made-up packages wait again
    private bool Installed(string hostId) => _installs.TryGetValue(hostId, out var i) && Elapsed(i.At) is >= InstallSeconds and < 3600
        // a restart with the kernel puts everything in that waits
        || _restarts.TryGetValue(hostId, out var r) && r.Kernel && Elapsed(r.At) is >= RestartSeconds and < 3600;

    // a made-up machine needs a restart only after an install with a new kernel went in, and keeps needing it: nothing restarts it
    private bool Rebooting(string hostId) => _installs.TryGetValue(hostId, out var i) && i.Restart && Elapsed(i.At) >= InstallSeconds;

    public ValueTask<IReadOnlyList<HostUpdates>> Updates(string? person) => new(Packages());

    private IReadOnlyList<HostUpdates> Packages()
    {
        const string Sec = "debian-security", Deb = "debian", Ms = "Windows Update";
        PackageUpdate U(string n, string a, string b, PackageKind k, int kb, string src) => new(n, a, b, k, kb, src);
        // the sizes add up to 212 MB and 1.1 GB (kB of 1024 bytes, shown with 1000), as in the agreed design
        List<PackageUpdate> heim =
        [
            U("openssl", "3.5.1-1", "3.5.4-1+deb13u1", PackageKind.Security, 2100, Sec), U("curl", "8.14.1-2", "8.14.1-2+deb13u1", PackageKind.Security, 310, Sec),
            U("linux-image-amd64", "6.12.5-1", "6.12.119-1", PackageKind.Kernel, 158_401, Deb), U("libc6", "2.41-12", "2.41-12+deb13u1", PackageKind.Security, 3400, Sec),
            U("docker-ce", "29.4.1", "29.4.2", PackageKind.Normal, 24000, "download.docker.com"), U("git", "2.47.2-1", "2.47.3-1", PackageKind.Normal, 8900, Deb),
            U("python3", "3.13.2-1", "3.13.3-1", PackageKind.Normal, 580, Deb), U("vim", "9.1.1230-1", "9.1.1250-1", PackageKind.Normal, 1700, Deb), U("tzdata", "2025a-3", "2025b-1", PackageKind.Normal, 260, Deb),
            U("ca-certificates", "20241223", "20250419", PackageKind.Normal, 160, Deb), U("systemd", "257.5-2", "257.6-1", PackageKind.Normal, 4300, Deb), U("bash", "5.2.37-2", "5.2.37-2+b1", PackageKind.Normal, 1400, Deb),
            U("nano", "8.4-1", "8.4-2", PackageKind.Normal, 700, Deb), U("tar", "1.35+dfsg-3", "1.35+dfsg-3.1", PackageKind.Normal, 820, Deb),
        ];
        List<PackageUpdate> office =
        [
            U("KB5048667", "26100.2454", "26100.2605", PackageKind.Security, 1_000_000, Ms), U("KB5048652", "4.8.9290", "4.8.9300", PackageKind.Normal, 74_219, Ms),
        ];
        var read = time.GetUtcNow().AddHours(-3);
        if (set?.Fleet == true) return Installs(FleetPackages(heim, U, read, KernelWaiting));
        IReadOnlyList<HostUpdates> list =
        [
            new(Heim, "Home server", HostState.On, CopyKind.Btrfs, heim.Count, heim.Count(p => p.Kind == PackageKind.Security), true, heim, ListsCheckedAt: read),
            new(Werk, "Office PC", HostState.On, CopyKind.ListOnly, office.Count, 1, false, office, ListsCheckedAt: time.GetUtcNow().AddHours(-1)),
            new(Pve, "Proxmox", HostState.Warn, CopyKind.Zfs, 0, 0, false, [], ListsCheckedAt: time.GetUtcNow().AddDays(-4), ListsOld: true, Guests: true),
            new(Win, "Laptop", HostState.On, CopyKind.Unknown, 0, 0, false, [], ListsCheckedAt: read),
        ];
        if (set?.Big == true) list = FakeBigSet.Packages(list, time.GetUtcNow());
        return Installs(list);
    }

    private IReadOnlyList<HostUpdates> Installs(IReadOnlyList<HostUpdates> list) =>
        [.. list.Select(h => Installed(h.HostId) ? h with { Open = 0, Security = 0, Kernel = false, Packages = [], ListsCheckedAt = time.GetUtcNow(), ListsOld = false } : h)];
}
