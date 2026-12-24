using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>
/// The machines of each person as JulOS knows them (every call names the person's <c>sub</c>; a person sees only their own machines, and an id that is not in their list is unknown to them; the readings are kept per person in a <see cref="JulosReader"/>): the hosts door (<c>GET /api/hosts/v1</c>, right <c>hosts</c>) for the list and the agent door (<c>POST /api/agent/v1/hosts/{id}/request</c>, right <c>agent</c>) for what each agent reports
/// (<c>/v1/host/sysinfo</c>, <c>updates</c>, <c>units</c>, <c>processes</c>), through the connection the base holds (<see cref="IHubLink"/>, decision 416). JulOS forwards blindly; what the agent answers is mapped by <see cref="AgentMap"/>.
/// <para>
/// Every reading is kept in memory for a short time (the machines and their sysinfo 5 s, processes 5 s, services 30 s, updates 10 min: an update check takes seconds on the machine), so a page that asks several things and the sampler cost one call each.
/// A reading that cannot be had is a <see cref="HostProblem"/>, never an exception: JulOS away, not permitted, the person unknown, no agent, the agent off, too old (no path for the processes), an answer that is no answer.
/// </para>
/// <para>
/// Nothing is logged but a word of the problem and the machine's number in the list: not the key, not the person, not an answer. A command line (<see cref="ProcessInfo.Command"/>) may hold a secret; it lives in memory in the reading and goes
/// to the signed-in person's page, which holds <c>rechner.read</c>.
/// </para>
/// </summary>
public sealed class JulosHosts : IHostSource, IDisposable
{
    public static readonly TimeSpan SnapshotKeep = TimeSpan.FromSeconds(5), ProcessKeep = TimeSpan.FromSeconds(5), ServiceKeep = TimeSpan.FromSeconds(30), UpdateKeep = TimeSpan.FromMinutes(10);
    public const string FirstVersionWithProcesses = "0.14.0";

    private readonly IHubLink _link;
    private readonly TimeProvider _time;
    private readonly ILogger<JulosHosts> _log;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, JulosReader> _readers = new();

    /// <param name="handler">A test passes a handler that reaches a made-up JulOS in memory; the real one connects with no redirect, no proxy and no cookie.</param>
    public JulosHosts(IHubLink link, TimeProvider time, ILogger<JulosHosts> log, HttpMessageHandler? handler = null)
    {
        _link = link;
        _time = time;
        _log = log;
        _http = HubHttp.Client(handler);
    }

    public void Dispose()
    {
        _http.Dispose();
        foreach (var r in _readers.Values) r.Dispose();
    }

    /// <summary>The reader of one person (no person: the reader that says NoPerson). Keyed by the JulOS sub, which comes from the accounts, never from a request.</summary>
    private JulosReader Reader(string? person) => _readers.GetOrAdd(person ?? "", _ => new JulosReader(_link, person, _time, _log, _http));

    public int UpdatesOpen(string? person) => person is null ? 0 : Reader(person).UpdatesOpen;
    public ValueTask<HostReading<HostSummary>> Hosts(string? person) => Reader(person).Hosts();
    public ValueTask<HostReading<HostSummary>> HostsFor(string? person, string hostId) => Reader(person).Hosts(hostId);
    public ValueTask<PerformanceData?> Performance(string? person, string hostId) => Reader(person).Performance(hostId);
    public ValueTask<HostReading<ProcessInfo>> Processes(string? person, string hostId) => Reader(person).Processes(hostId);
    public ValueTask<Sample?> Sample(string? person, string hostId) => Reader(person).Sample(hostId);
    public ValueTask<HostReading<MachineService>> Services(string? person, string hostId) => Reader(person).Services(hostId);
    public ValueTask<IReadOnlyList<HostUpdates>> Updates(string? person) => Reader(person).Updates();
    public IReadOnlyList<MachineService>? ServicesKnown(string? person, string hostId) => person is null ? null : Reader(person).ServicesKnown(hostId);

    public ValueTask<RestartOrder> PowerOff(string? person, string hostId, string jobId, CancellationToken ct) => Restarting(person, hostId, "/v1/host/poweroff", new { job = jobId }, ct);

    public ValueTask<RestartOrder> Reboot(string? person, string hostId, string jobId, CancellationToken ct) => Restarting(person, hostId, "/v1/host/reboot", new { job = jobId }, ct);

    // systemd names a unit with its ending; the list shows services without it. A restart may take the agent a while
    public const int ServiceSeconds = 60;

    public async ValueTask<RestartOrder> RestartService(string? person, string hostId, string unit, string jobId, CancellationToken ct)
    {
        var order = await Reader(person).OrderWithCode(hostId, "/v1/host/service/restart", new { job = jobId, unit = unit + ".service" }, ServiceSeconds, ct);
        Forget(hostId);
        return order;
    }

    public const int RefreshSeconds = 120, InstallSeconds = 10;

    public async ValueTask<HostUpdates?> ReadPackages(string? person, string hostId)
    {
        Forget(hostId);
        return await Reader(person).ReadPackages(hostId);
    }

    public async ValueTask<OrderResult> RefreshLists(string? person, string hostId, CancellationToken ct)
    {
        var result = await Reader(person).Order(hostId, "/v1/host/updates/refresh", new { job = Guid.CreateVersion7().ToString("N") }, RefreshSeconds, ct);
        if (result is OrderResult.Taken or OrderResult.Pending) Forget(hostId);
        return result;
    }

    public ValueTask<OrderResult> InstallAll(string? person, string hostId, string jobId, CancellationToken ct) =>
        Writing(person, hostId, "/v1/host/updates/install", new { job = jobId, all = true }, ct);

    public ValueTask<OrderResult> Repair(string? person, string hostId, string jobId, CancellationToken ct) =>
        Writing(person, hostId, "/v1/host/updates/repair", new { job = jobId }, ct);

    private async ValueTask<OrderResult> Writing(string? person, string hostId, string path, object body, CancellationToken ct)
    {
        // a short wait: the agent goes on by itself, and a quick refusal (not allowed, busy) still comes back
        var result = await Reader(person).Order(hostId, path, body, InstallSeconds, ct);
        if (result is OrderResult.Taken or OrderResult.Pending) Forget(hostId);
        return result;
    }

    public ValueTask<HostReading<AgentJob>> Jobs(string? person, string hostId, CancellationToken ct) => Reader(person).Jobs(hostId, ct);

    public ValueTask<RestartOrder> Restart(string? person, string hostId, string jobId, bool kernel, CancellationToken ct) =>
        Restarting(person, hostId, "/v1/host/restart", new { job = jobId, kernel }, ct);

    // the agent answers a repair only at its end: no answer in time is unknown, and its state is read
    public ValueTask<RestartOrder> RepairRestart(string? person, string hostId, string jobId, CancellationToken ct) =>
        Restarting(person, hostId, "/v1/host/restart/repair", new { job = jobId }, ct);

    private async ValueTask<RestartOrder> Restarting(string? person, string hostId, string path, object body, CancellationToken ct)
    {
        var order = await Reader(person).OrderWithCode(hostId, path, body, InstallSeconds, ct);
        if (order.Result is OrderResult.Taken or OrderResult.Pending || order.Code is not null) Forget(hostId);
        return order;
    }

    public ValueTask<RestartReading?> ReadRestart(string? person, string hostId, CancellationToken ct) => Reader(person).Restart(hostId, ct);

    public ValueTask<IReadOnlyList<HostContainer>?> Containers(string? person, string hostId, CancellationToken ct) => Reader(person).Containers(hostId, ct);

    // the kept packages of a machine are dropped for everybody who has it
    private void Forget(string hostId)
    {
        foreach (var reader in _readers.Values) reader.Forget(hostId);
    }
}

/// <summary>What one person reads: their machines, their readings kept in memory, their curves. One per JulOS person (<see cref="JulosHosts"/> makes them), so no cache is shared between two people.</summary>
internal sealed class JulosReader : IDisposable
{
    private const int Points = 60, MaxTracked = 4000;
    private static TimeSpan SnapshotKeep => JulosHosts.SnapshotKeep;
    private static TimeSpan ProcessKeep => JulosHosts.ProcessKeep;
    private static TimeSpan ServiceKeep => JulosHosts.ServiceKeep;
    private static TimeSpan UpdateKeep => JulosHosts.UpdateKeep;

    private readonly IHubLink _link;
    private readonly string? _sub;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly HttpClient _http;  // shared, owned by JulosHosts
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _state = new();

    private Snapshot? _snap;                                             // the last reading of all machines
    private (DateTimeOffset At, HostProblem Problem, IReadOnlyList<AgentMap.DoorHost> Hosts)? _door;
    private readonly Dictionary<string, (DateTimeOffset At, Machine Machine)> _read = [];     // what each agent said last
    private readonly Dictionary<string, Dictionary<string, List<double>>> _series = [];
    private readonly Dictionary<string, (DateTimeOffset At, long Rx, long Tx)> _net = [];
    private readonly Dictionary<string, (DateTimeOffset At, HostReading<ProcessInfo> Reading)> _procs = [];
    private readonly Dictionary<string, (DateTimeOffset At, HostReading<MachineService> Reading)> _services = [];
    private readonly Dictionary<string, (DateTimeOffset At, HostUpdates Updates)> _updates = [];
    private readonly Dictionary<string, (DateTimeOffset Until, RestartReading Reading)> _restarts = [];
    private readonly HashSet<string> _updating = [];
    private readonly Dictionary<string, int> _forgotten = [];      // a reading that was on its way when the packages were dropped is not kept
    private readonly Dictionary<(string Host, int Pid, long Start), List<double>> _pidSeries = [];
    private volatile int _updatesOpen;

    /// <summary>A machine as the last reading holds it: what the door said, what the agent said, and what is wrong.</summary>
    private sealed record Machine(AgentMap.DoorHost Door, AgentSys? Sys, HostProblem Problem, double NetIn, double NetOut, HostSummary Summary);

    private sealed record Snapshot(DateTimeOffset At, HostProblem Problem, IReadOnlyList<Machine> Machines);

    public JulosReader(IHubLink link, string? sub, TimeProvider time, ILogger log, HttpClient http)
    {
        _link = link;
        _sub = sub;
        _time = time;
        _log = log;
        _http = http;
    }

    public void Dispose() => _gate.Dispose();

    public int UpdatesOpen => _updatesOpen;

    // ---- the calls to JulOS ----------------------------------------------------------------------------------------------------------------------

    private Task<HubHttp.Reply> Send(HubDoor door, string sub, HttpMethod method, string path, object? body, TimeSpan limit, CancellationToken ct) => HubHttp.Send(_http, door, sub, method, path, body, limit, ct);

    /// <summary>The problem a JulOS answer (not the agent's own) stands for; None for 200.</summary>
    private static HostProblem OfReply(HubHttp.Reply r) => !r.Reached ? HostProblem.Away : r.Status switch
    {
        200 => HostProblem.None,
        401 or 403 => HostProblem.NotPermitted,
        404 when r.Code == "unknown_person" => HostProblem.NoPerson,
        404 => HostProblem.Unreadable,
        409 when r.Code == "no_agent" => HostProblem.NoAgent,
        409 => HostProblem.Offline,
        429 or 502 or 504 => HostProblem.Unreadable,
        _ => HostProblem.Away,
    };

    /// <summary>One request to the agent of a machine. The problem is None only when JulOS forwarded it and the agent answered 200; the agent's own refusal (403) is NotPermitted, a path it does not know (an agent before 0.14.0) is TooOld.</summary>
    private async Task<(HostProblem Problem, JsonElement Body)> Ask(HubDoor door, string sub, string hostId, string agentPath, int seconds, CancellationToken ct)
    {
        var reply = await Send(door, sub, HttpMethod.Post, "/api/agent/v1/hosts/" + hostId + "/request", new { method = "GET", path = agentPath, timeout = seconds }, TimeSpan.FromSeconds(seconds + 5), ct);
        if (OfReply(reply) is var problem && problem != HostProblem.None) return (problem, default);
        var body = reply.Body;
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("status", out var st) || st.ValueKind != JsonValueKind.Number || !st.TryGetInt32(out var inner)) return (HostProblem.Unreadable, default);
        var answer = body.TryGetProperty("body", out var b) ? b : default;
        return inner switch
        {
            200 => answer.ValueKind == JsonValueKind.Object ? (HostProblem.None, answer) : (HostProblem.Unreadable, default),
            403 => (HostProblem.NotPermitted, default),
            404 when answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String && err.GetString() == "unbekannt" => (HostProblem.TooOld, default),
            _ => (HostProblem.Unreadable, default),
        };
    }

    // ---- the machines ----------------------------------------------------------------------------------------------------------------------------

    private async Task<(HubDoor? Door, string? Sub, HostProblem Problem)> Connection(CancellationToken ct)
    {
        var door = await _link.Open(ct);
        if (door is null) return (null, null, HostProblem.NoJulos);
        var sub = _sub;
        return sub is null ? (null, null, HostProblem.NoPerson) : (door, sub, HostProblem.None);
    }

    /// <summary>
    /// The machines as they are now. With <paramref name="only"/> only that machine's agent is asked ("" asks none): the others are what was read last, else only whether their agent is connected. Each reading of an agent is kept 5 s,
    /// whoever asked for it.
    /// </summary>
    private async ValueTask<Snapshot> Current(CancellationToken ct = default, string? only = null)
    {
        var snap = _snap;
        if (snap is not null && _time.GetUtcNow() - snap.At < SnapshotKeep) return snap;
        await _gate.WaitAsync(ct);
        try
        {
            snap = _snap;
            if (snap is not null && _time.GetUtcNow() - snap.At < SnapshotKeep) return snap;
            _round = [];
            try { snap = await Build(only, ct); }
            finally
            {
                if (only is null) _warned = _round;
                else _warned.UnionWith(_round);
            }
            if (only is null) _snap = snap;
            return snap;
        }
        finally { _gate.Release(); }
    }

    private async Task<(DateTimeOffset At, HostProblem Problem, IReadOnlyList<AgentMap.DoorHost> Hosts)> Door(HubDoor door, string sub, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (_door is { } kept && now - kept.At < SnapshotKeep) return kept;
        var list = await Send(door, sub, HttpMethod.Get, "/api/hosts/v1", null, TimeSpan.FromSeconds(10), ct);
        if (OfReply(list) is var listed && listed != HostProblem.None)
        {
            _door = (now, listed is HostProblem.Unreadable or HostProblem.NoAgent or HostProblem.Offline ? HostProblem.Away : listed, []);
        }
        else
        {
            var found = AgentMap.DoorHosts(list.Body);
            _door = (now, found.Count == 0 ? HostProblem.NoHosts : HostProblem.None, found);
        }
        return _door.Value;
    }

    private async Task<Snapshot> Build(string? only, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var (door, sub, problem) = await Connection(ct);
        if (door is null || sub is null) return new(now, problem, []);
        var list = await Door(door, sub, ct);
        if (list.Problem != HostProblem.None)
        {
            if (list.Problem != HostProblem.NoHosts) Warn(list.Problem);
            return new(list.At, list.Problem, []);
        }
        var hosts = list.Hosts;
        bool Fresh(string id) => _read.TryGetValue(id, out var r) && now - r.At < SnapshotKeep;

        // sysinfo of the asked agents, together
        var asked = hosts.Where(h => h.Agent is { Online: true } && (only is null || h.Id == only) && !Fresh(h.Id)).ToList();
        var sys = await Task.WhenAll(asked.Select(h => Ask(door, sub, h.Id, "/v1/host/sysinfo", 10, ct)));
        for (var i = 0; i < asked.Count; i++)
        {
            var (p, body) = sys[i];
            _read[asked[i].Id] = (now, MakeMachine(asked[i], p == HostProblem.None ? AgentMap.Sys(body) : null, p, now));
        }

        // an update check of a machine that has none yet runs beside it (the first page waits for it once, later ones read the memory); a view of one machine checks none, and the sampler's list checks without waiting
        var machines = new List<Machine>();
        var fetchUpdates = new List<Task>();
        var oldest = list.At;
        for (var i = 0; i < hosts.Count; i++)
        {
            var h = hosts[i];
            Machine m;
            if (h.Agent is not { Online: true })
            {
                _read.Remove(h.Id);
                m = MakeMachine(h, null, h.Agent is null ? HostProblem.NoAgent : HostProblem.Offline, now);
            }
            else if (_read.TryGetValue(h.Id, out var r) && (r.Machine.Problem == HostProblem.None || Fresh(h.Id)))
            {
                m = r.Machine with { Door = h };
                if (r.At < oldest) oldest = r.At;
            }
            else m = new(h, null, HostProblem.None, 0, 0, Down(h, HostProblem.None) with { State = HostState.On });       // not asked: connected is all that is known
            if (m.Problem != HostProblem.None) Warn(m.Problem, i);
            machines.Add(m);
            if (m.Sys is null) continue;
            // the sampler's list ("") keeps the update checks going while nobody opens a page, without waiting for them
            if (only is "" && Stale(h.Id)) _ = RefreshQuietly(door, sub, m);
            if (only is not null) continue;
            if (NeedsUpdates(h.Id)) fetchUpdates.Add(RefreshUpdates(door, sub, m, ct));
            else if (Stale(h.Id)) _ = RefreshQuietly(door, sub, m);
        }
        if (fetchUpdates.Count > 0) await Task.WhenAll(fetchUpdates);
        // the summaries carry the open updates: made again now that the readings are in
        var final = machines.Select(m => m with { Summary = WithUpdates(m.Summary, m.Door.Id) }).ToList();
        var linked = ContainerRules.Link([.. final.Select(m => m.Summary)]);
        final = [.. final.Select((m, i) => m with { Summary = linked[i] })];
        if (only is null or "") _updatesOpen = final.Count(m => m.Summary.UpdatesOpen > 0);
        // as old as its oldest part, so no reading is kept longer than 5 s
        return new(oldest, HostProblem.None, final);
    }

    private HashSet<string> _warned = [], _round = [];

    /// <summary>Says a problem once while it lasts (a page asks every few seconds): a word of the problem and the number of the machine in the list, nothing else.</summary>
    private void Warn(HostProblem problem, int? machine = null)
    {
        var text = problem + (machine is { } n ? " (machine " + (n + 1).ToString(CultureInfo.InvariantCulture) + ")" : "");
        _round.Add(text);
        if (!_warned.Contains(text)) _log.LogWarning("JulOS machines: {Problem}", text);
    }

    private void Push(string host, string key, double value)
    {
        lock (_state)
        {
            if (!_series.TryGetValue(host, out var byKey)) _series[host] = byKey = [];
            if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
            list.Add(Math.Round(value, 1));
            if (list.Count > Points) list.RemoveAt(0);
        }
    }

    private IReadOnlyList<double> Series(string host, string key)
    {
        lock (_state) return _series.TryGetValue(host, out var byKey) && byKey.TryGetValue(key, out var list) ? [.. list] : [];
    }

    private Machine MakeMachine(AgentMap.DoorHost h, AgentSys? sys, HostProblem problem, DateTimeOffset now)
    {
        if (sys is null) return new(h, null, problem, 0, 0, Down(h, problem));
        double netIn = 0, netOut = 0;
        lock (_state)
        {
            if (_net.TryGetValue(h.Id, out var before) && now > before.At && sys.NetRxBytes >= before.Rx && sys.NetTxBytes >= before.Tx)
            {
                var seconds = (now - before.At).TotalSeconds;
                netIn = Math.Round((sys.NetRxBytes - before.Rx) / seconds / 1e6, 2);
                netOut = Math.Round((sys.NetTxBytes - before.Tx) / seconds / 1e6, 2);
            }
            _net[h.Id] = (now, sys.NetRxBytes, sys.NetTxBytes);
        }
        Push(h.Id, "cpu", sys.CpuNow);
        Push(h.Id, "mem", sys.MemUsedPercent);
        Push(h.Id, "net", netIn + netOut);
        if (sys.Temps.Count > 0) Push(h.Id, "temp", sys.Temps.Max(t => t.C));
        for (var i = 0; i < Math.Min(sys.Disks.Count, 4); i++) Push(h.Id, "disk" + i, sys.Disks[i].Percent);
        for (var i = 0; i < sys.CpuCores.Count; i++) Push(h.Id, "core" + i, sys.CpuCores[i]);
        return new(h, sys, HostProblem.None, netIn, netOut, Summary(h, sys, 0, 0, false) with { NetIn = netIn, NetOut = netOut, Boot = new(sys.BootId, now.AddSeconds(-sys.UptimeSeconds), sys.Kernel, sys.Cpus, sys.MemTotal) });
    }

    private static HostSummary Down(AgentMap.DoorHost h, HostProblem problem) =>
        new(h.Id, h.Name, HostState.Down, h.Os ?? "", "", 0, 0, 0, 0, 0, 0, 0, 0, 0, false, [], [], problem, RunsDocker(h));

    /// <summary>Whether the agent of a machine says it has docker (its hello word <c>docker</c>, which the hosts door passes on as a capability).</summary>
    private static bool RunsDocker(AgentMap.DoorHost h) => h.Agent?.Caps.Contains("docker") == true;

    private HostSummary Summary(AgentMap.DoorHost h, AgentSys s, int updates, int security, bool reboot)
    {
        const double Gb = 1024.0 * 1024 * 1024;
        var root = s.Root;
        var memGb = s.MemTotal / Gb;
        var cpu = Math.Round(s.CpuNow, 1);
        // whether a machine is a warning says the rule of the first page (NeedsRules), from more than one reading
        return new(h.Id, h.Name, HostState.On, s.Os.Length > 0 ? s.Os : h.Os ?? "", s.Kernel, s.Cpus, Math.Round(memGb, 1), Math.Round((s.MemTotal - s.MemAvailable) / Gb, 1),
            root is null ? 0 : Math.Round(root.TotalBytes / Gb, 0), root is null ? 0 : Math.Round(root.FreeBytes / Gb, 0), (int)(s.UptimeSeconds / 86400), cpu, updates, security, reboot || s.RebootRequired || s.NewKernel is { Length: > 0 },
            Series(h.Id, "cpu"), Series(h.Id, "mem"), Docker: RunsDocker(h))
        {
            Disks = [.. s.Disks.Take(8).Select(d => new DiskUse(d.Mount, Math.Round(d.TotalBytes / Gb, 1), Math.Round((d.TotalBytes - d.FreeBytes) / Gb, 1)))],
            NewKernel = s.NewKernel is { Length: > 0 },
            SaysProxmox = s.Proxmox == true,
            Container = s.Container,
            // an agent that names no abilities at all does not say whether there is Docker either
            Shutdown = ShutdownRules.Known(s.Os.Length > 0 ? s.Os : h.Os ?? "", s.Proxmox, h.Agent is { Caps.Count: > 0 } ? RunsDocker(h) : null, s.Container),
        };
    }

    private HostSummary WithUpdates(HostSummary summary, string id)
    {
        lock (_state)
            return _updates.TryGetValue(id, out var u) && summary.Problem == HostProblem.None
                ? summary with { UpdatesOpen = u.Updates.Open, UpdatesSecurity = u.Updates.Security, KernelWaits = u.Updates.Packages.Any(p => p.Kernel) }
                : summary;
    }

    private Machine? Find(Snapshot snap, string hostId) => snap.Machines.FirstOrDefault(m => m.Door.Id == hostId);

    public async ValueTask<HostReading<HostSummary>> Hosts(string? only = null)
    {
        var snap = await Current(only: only);
        return snap.Problem != HostProblem.None ? HostReading<HostSummary>.Failed(snap.Problem) : HostReading<HostSummary>.Of([.. snap.Machines.Select(m => m.Summary)]);
    }

    // ---- updates ---------------------------------------------------------------------------------------------------------------------------------

    private bool NeedsUpdates(string id)
    {
        lock (_state) return !_updates.ContainsKey(id);
    }

    private bool Stale(string id)
    {
        lock (_state) return !_updates.TryGetValue(id, out var u) || _time.GetUtcNow() - u.At >= UpdateKeep;
    }

    private async Task RefreshUpdates(HubDoor door, string sub, Machine m, CancellationToken ct)
    {
        lock (_state) if (!_updating.Add(m.Door.Id)) return;
        try
        {
            await FetchUpdates(door, sub, m, ct);
        }
        finally { lock (_state) _updating.Remove(m.Door.Id); }
    }

    private async Task<HostUpdates> FetchUpdates(HubDoor door, string sub, Machine m, CancellationToken ct)
    {
        int before;
        lock (_state) before = _forgotten.GetValueOrDefault(m.Door.Id);
        var (problem, body) = await Ask(door, sub, m.Door.Id, "/v1/host/updates", 60, ct);
        var read = problem == HostProblem.None
            ? AgentMap.Updates(m.Door, m.Summary.State, m.Sys, body)
            : new HostUpdates(m.Door.Id, m.Door.Name, m.Summary.State, AgentMap.CopyOf(m.Sys), 0, 0, false, [], problem);
        lock (_state)
            if (_forgotten.GetValueOrDefault(m.Door.Id) == before) _updates[m.Door.Id] = (_time.GetUtcNow(), read);
        return read;
    }

    public void Forget(string hostId)
    {
        lock (_state)
        {
            _updates.Remove(hostId);
            _restarts.Remove(hostId);
            _services.Remove(hostId);
            _forgotten[hostId] = _forgotten.GetValueOrDefault(hostId) + 1;
        }
    }

    public async ValueTask<HostUpdates?> ReadPackages(string hostId)
    {
        var snap = await Current();
        if (Find(snap, hostId) is not { } m) return null;
        var (door, sub, problem) = await Connection(default);
        if (m.Problem != HostProblem.None || door is null || sub is null)
            return new(m.Door.Id, m.Door.Name, HostState.Down, CopyKind.Unknown, 0, 0, false, [], m.Problem != HostProblem.None ? m.Problem : problem);
        return await FetchUpdates(door, sub, m, default);
    }

    // ---- orders and jobs ----------------------------------------------------------------------------------------------------------------------------

    /// <summary>One writing order to the agent of one of the person's own machines.</summary>
    public async ValueTask<OrderResult> Order(string hostId, string agentPath, object body, int seconds, CancellationToken ct) => (await OrderWithCode(hostId, agentPath, body, seconds, ct)).Result;

    /// <summary>The same, with the word the agent gave for a refusal of its own.</summary>
    public async ValueTask<RestartOrder> OrderWithCode(string hostId, string agentPath, object body, int seconds, CancellationToken ct)
    {
        var snap = await Current(ct);
        if (Find(snap, hostId) is not { } m) return new(OrderResult.Refused);
        if (m.Problem is HostProblem.Offline or HostProblem.NoAgent) return new(OrderResult.Offline);
        var (door, sub, _) = await Connection(ct);
        if (door is null || sub is null) return new(OrderResult.Refused);
        var reply = await Send(door, sub, HttpMethod.Post, "/api/agent/v1/hosts/" + hostId + "/request", new { method = "POST", path = agentPath, body, timeout = seconds }, TimeSpan.FromSeconds(seconds + 5), ct);
        if (!reply.Reached) return new(OrderResult.Pending);
        switch (reply.Status)
        {
            case 200: break;
            // no_agent proves nothing was sent; agent_offline may be the link breaking after the order went out
            case 409: return new(reply.Code == "no_agent" ? OrderResult.Offline : OrderResult.Pending);
            case 429: return new(OrderResult.Busy);
            case >= 500: return new(OrderResult.Pending);       // agent_timeout, agent_bad_answer: the order may run
            default: return new(OrderResult.Refused);           // 401, 403, 404 of JulOS itself
        }
        if (reply.Body.ValueKind != JsonValueKind.Object || !reply.Body.TryGetProperty("status", out var st) || st.ValueKind != JsonValueKind.Number || !st.TryGetInt32(out var inner)) return new(OrderResult.Pending);
        var said = reply.Body.TryGetProperty("body", out var told) && told.ValueKind == JsonValueKind.Object && told.TryGetProperty("error", out var why) && why.ValueKind == JsonValueKind.String ? why.GetString() : null;
        return inner switch
        {
            403 => new(OrderResult.NotPermitted, said),
            409 or 429 => new(OrderResult.Busy, said),
            400 or 404 => new(OrderResult.Refused, said),
            _ => new(OrderResult.Taken),                        // 200, or a failure of the job itself: it is in the job list
        };
    }

    public async ValueTask<HostReading<AgentJob>> Jobs(string hostId, CancellationToken ct)
    {
        var snap = await Current(ct);
        if (Find(snap, hostId) is not { } m) return HostReading<AgentJob>.Failed(snap.Problem != HostProblem.None ? snap.Problem : HostProblem.Unreadable);
        if (m.Problem != HostProblem.None) return HostReading<AgentJob>.Failed(m.Problem);
        var (door, sub, problem) = await Connection(ct);
        if (door is null || sub is null) return HostReading<AgentJob>.Failed(problem);
        var (p, body) = await Ask(door, sub, hostId, "/v1/host/jobs", 10, ct);
        return p != HostProblem.None ? HostReading<AgentJob>.Failed(p) : HostReading<AgentJob>.Of(AgentMap.Jobs(body));
    }

    private static readonly TimeSpan RestartKeep = TimeSpan.FromSeconds(2), NoRestartKeep = TimeSpan.FromMinutes(10);

    /// <summary>What a machine says about its restart, kept for two seconds; that an agent is too old for it is kept longer.</summary>
    public async ValueTask<IReadOnlyList<HostContainer>?> Containers(string hostId, CancellationToken ct)
    {
        var snap = await Current(ct);
        if (Find(snap, hostId) is not { Problem: HostProblem.None }) return null;
        lock (_state) if (_containers is { } kept && kept.Host == hostId && _time.GetUtcNow() < kept.Until) return kept.List;
        var (door, sub, _) = await Connection(ct);
        if (door is null || sub is null) return null;
        var (p, body) = await Ask(door, sub, hostId, "/v1/host/docker", 10, ct);
        var list = p == HostProblem.None ? AgentMap.Containers(body) : null;
        // short: right before a start it must be what runs now
        lock (_state) _containers = (hostId, _time.GetUtcNow() + TimeSpan.FromSeconds(3), list);
        return list;
    }

    private (string Host, DateTimeOffset Until, IReadOnlyList<HostContainer>? List)? _containers;

    public async ValueTask<RestartReading?> Restart(string hostId, CancellationToken ct)
    {
        var snap = await Current(ct);
        if (Find(snap, hostId) is not { } m) return snap.Problem == HostProblem.None ? null : new(snap.Problem);
        if (m.Problem != HostProblem.None) return new(m.Problem);
        lock (_state) if (_restarts.TryGetValue(hostId, out var kept) && _time.GetUtcNow() < kept.Until) return kept.Reading;
        var (door, sub, problem) = await Connection(ct);
        if (door is null || sub is null) return new(problem);
        var (p, body) = await Ask(door, sub, hostId, "/v1/host/restart", 10, ct);
        RestartReading reading;
        if (p != HostProblem.None) reading = new(p);
        else
        {
            // the words of the permission file. JulOS sends only /v1/host/* to the system service: on a machine without a session agent nobody answers this path (409 no_agent), and then the words are not known
            var (asked, health) = await Ask(door, sub, hostId, "/v1/health", 10, ct);
            reading = AgentMap.Restart(body, asked == HostProblem.None ? health : null);
        }
        lock (_state) _restarts[hostId] = (_time.GetUtcNow() + (p == HostProblem.TooOld ? NoRestartKeep : RestartKeep), reading);
        return reading;
    }

    /// <summary>A stale check runs beside the page that found it: the page shows the last one, the next page the new one. A failure is the check's own (it keeps the last result's place with its problem), never the page's.</summary>
    private async Task RefreshQuietly(HubDoor door, string sub, Machine m)
    {
        try { await RefreshUpdates(door, sub, m, CancellationToken.None); }
        catch (Exception e) when (e is not OutOfMemoryException) { Warn(HostProblem.Unreadable); }
    }

    public async ValueTask<IReadOnlyList<HostUpdates>> Updates()
    {
        var snap = await Current();
        var (door, sub, _) = snap.Problem == HostProblem.None ? await Connection(default) : default;
        var result = new List<HostUpdates>();
        foreach (var m in snap.Machines)
        {
            if (m.Problem != HostProblem.None || door is null || sub is null) { result.Add(new(m.Door.Id, m.Door.Name, HostState.Down, CopyKind.Unknown, 0, 0, false, [], m.Problem)); continue; }
            if (Stale(m.Door.Id)) await RefreshUpdates(door, sub, m, default);
            lock (_state) result.Add(_updates.TryGetValue(m.Door.Id, out var u) ? u.Updates with { State = m.Summary.State, Name = m.Door.Name, RootFree = AgentMap.Free(m.Sys, "/"), BootFree = AgentMap.Free(m.Sys, "/boot") } : new(m.Door.Id, m.Door.Name, m.Summary.State, CopyKind.Unknown, 0, 0, false, [], HostProblem.Unreadable));
        }
        _updatesOpen = result.Count(u => u.Open > 0);
        return result;
    }

    // ---- processes and services ------------------------------------------------------------------------------------------------------------------

    private IReadOnlyList<double> TrackPid(string host, int pid, long start, double cpu)
    {
        lock (_state)
        {
            if (_pidSeries.Count > MaxTracked) _pidSeries.Clear();
            if (!_pidSeries.TryGetValue((host, pid, start), out var list)) _pidSeries[(host, pid, start)] = list = [];
            list.Add(cpu);
            if (list.Count > 30) list.RemoveAt(0);
            return [.. list];
        }
    }

    public async ValueTask<HostReading<ProcessInfo>> Processes(string hostId)
    {
        var snap = await Current(only: hostId);
        if (Find(snap, hostId) is not { } m) return HostReading<ProcessInfo>.Failed(snap.Problem);
        if (m.Problem != HostProblem.None) return HostReading<ProcessInfo>.Failed(m.Problem);
        if (m.Door.Agent is { } agent && !AgentMap.VersionAtLeast(agent.Version, JulosHosts.FirstVersionWithProcesses)) return HostReading<ProcessInfo>.Failed(HostProblem.TooOld);
        lock (_state) if (_procs.TryGetValue(hostId, out var kept) && _time.GetUtcNow() - kept.At < ProcessKeep) return kept.Reading;
        var (door, sub, problem) = await Connection(default);
        if (door is null || sub is null) return HostReading<ProcessInfo>.Failed(problem);
        var (p, body) = await Ask(door, sub, hostId, "/v1/host/processes", 20, default);
        var reading = p != HostProblem.None ? HostReading<ProcessInfo>.Failed(p) : HostReading<ProcessInfo>.Of(AgentMap.Processes(body, _time.GetUtcNow(), (pid, start, cpu) => TrackPid(hostId, pid, start, cpu)), AgentMap.WholeList(body));
        lock (_state) _procs[hostId] = (_time.GetUtcNow(), reading);
        return reading;
    }

    public async ValueTask<HostReading<MachineService>> Services(string hostId)
    {
        var snap = await Current(only: hostId);
        if (Find(snap, hostId) is not { } m) return HostReading<MachineService>.Failed(snap.Problem);
        if (m.Problem != HostProblem.None) return HostReading<MachineService>.Failed(m.Problem);
        lock (_state) if (_services.TryGetValue(hostId, out var kept) && _time.GetUtcNow() - kept.At < ServiceKeep) return kept.Reading;
        var (door, sub, problem) = await Connection(default);
        if (door is null || sub is null) return HostReading<MachineService>.Failed(problem);
        var (p, body) = await Ask(door, sub, hostId, "/v1/host/units", 30, default);
        var reading = p != HostProblem.None ? HostReading<MachineService>.Failed(p) : HostReading<MachineService>.Of(AgentMap.Services(body));
        lock (_state) _services[hostId] = (_time.GetUtcNow(), reading);
        return reading;
    }

    // ---- what the pages show ---------------------------------------------------------------------------------------------------------------------

    public async ValueTask<Sample?> Sample(string hostId)
    {
        var snap = await Current(only: hostId);
        if (Find(snap, hostId) is not { Sys: { } s } m) return null;
        var minute = _time.GetUtcNow();
        minute = new DateTimeOffset(minute.Year, minute.Month, minute.Day, minute.Hour, minute.Minute, 0, TimeSpan.Zero);
        return new(hostId, minute, 1, Math.Round(s.CpuNow, 2), Math.Round(s.MemUsedPercent, 2), 0, 0, m.NetIn, m.NetOut, s.Temps.Count > 0 ? s.Temps.Max(t => t.C) : null);
    }

    public async ValueTask<PerformanceData?> Performance(string hostId)
    {
        var snap = await Current(only: hostId);
        if (Find(snap, hostId) is not { } m) return null;
        var host = m.Summary;
        if (m.Sys is not { } s) return new(host, [], [], [], new Dictionary<string, IReadOnlyList<Fact>>());
        const double Gb = 1024.0 * 1024 * 1024;
        var tiles = new List<PerfTile>
        {
            new("cpu", Metric.Cpu, null, host.Cpu, 0, 0, host.Cpu >= 90, Series(hostId, "cpu")),
            new("mem", Metric.Memory, null, host.MemUsedGb, host.MemTotalGb, 0, host.MemPercent >= 85, Series(hostId, "mem")),
        };
        var facts = new Dictionary<string, IReadOnlyList<Fact>>();
        var procs = (await Processes(hostId)).Rows;
        var load = s.Load.Count >= 3 ? s.Load : [0, 0, 0];
        var cpuFacts = new List<Fact> { new("fact.load", FactKind.Percent, host.Cpu, Big: true) };
        if (procs.Count > 0) { cpuFacts.Add(new("fact.processes", FactKind.Count, procs.Count)); cpuFacts.Add(new("fact.threads", FactKind.Count, procs.Sum(p => p.Threads))); }
        cpuFacts.Add(new("fact.loadavg", FactKind.Triple, load[0], load[1], load[2]));
        cpuFacts.Add(new("fact.cores", FactKind.Count, host.Cores));
        cpuFacts.Add(new("fact.uptime", FactKind.Days, host.UptimeDays));
        facts["cpu"] = cpuFacts;
        facts["mem"] = [new("fact.used", FactKind.MemPair, host.MemUsedGb, host.MemTotalGb, Big: true), new("fact.share", FactKind.Percent, host.MemPercent, Big: true), new("fact.free", FactKind.Gb, s.MemAvailable / Gb)];
        for (var i = 0; i < Math.Min(s.Disks.Count, 4); i++)
        {
            var d = s.Disks[i];
            var id = "disk" + i;
            // the agent gives no throughput of a disk: the tile says so with a dash (a value of -1), and its line is how full it is
            tiles.Add(new(id, Metric.Disk, d.Mount, -1, d.Percent, 0, d.Percent >= 90, Series(hostId, id)));
            facts[id] = [new("fact.filled", FactKind.Percent, d.Percent, Big: true), new("fact.free", FactKind.Gb, d.FreeBytes / Gb, Big: true), new("fact.size", FactKind.Gb, d.TotalBytes / Gb)];
        }
        tiles.Add(new("net", Metric.Network, s.BusiestIface, Math.Round(m.NetIn + m.NetOut, 2), m.NetIn, m.NetOut, false, Series(hostId, "net")));
        facts["net"] = [new("fact.rate", FactKind.Mbs, m.NetIn + m.NetOut, Big: true), new("fact.down", FactKind.Mbs, m.NetIn), new("fact.up", FactKind.Mbs, m.NetOut)];
        if (s.Temps.Count > 0)
        {
            var hot = s.Temps.Max(t => t.C);
            tiles.Add(new("temp", Metric.Temperature, null, hot, 0, 0, hot >= 75, Series(hostId, "temp")));
            facts["temp"] = [new("fact.temp", FactKind.Celsius, hot, Big: true)];
        }
        var cores = s.CpuCores.Select((p, i) => new CoreLoad(i + 1, Math.Round(p, 0, MidpointRounding.AwayFromZero), Series(hostId, "core" + i))).ToList();
        var top = procs.OrderByDescending(p => p.Cpu).ThenBy(p => p.Name).Take(5).Select(p => new Consumer(p.Name, p.Pid, p.Cpu)).ToList();
        return new(host, tiles, cores, top, facts);
    }

    public IReadOnlyList<MachineService>? ServicesKnown(string hostId)
    {
        lock (_state) return _services.TryGetValue(hostId, out var kept) && kept.Reading.Problem == HostProblem.None ? kept.Reading.Rows : null;
    }
}
