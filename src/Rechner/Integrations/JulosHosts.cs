using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rechner.Hosts;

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
        // stopgap: belongs in base (CODE-07). The base has no public client for a door of the hub: its guarded connection (HubDirectory.GuardedConnectAsync) is internal. The address is checked before every call (UrlOk); the check of what a
        // name resolves to at the moment of connecting is the base's to give.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose()
    {
        _http.Dispose();
        foreach (var r in _readers.Values) r.Dispose();
    }

    /// <summary>The reader of one person (no person: the reader that says NoPerson). Keyed by the JulOS sub, which comes from the accounts, never from a request.</summary>
    private JulosReader Reader(string? person) => _readers.GetOrAdd(person ?? "", _ => new JulosReader(_link, person, _time, _log, _http));

    /// <summary>http only to this machine or an address inside a private network, https anywhere (the same rule as the base's for a hub address). The key never goes to anything else.</summary>
    public static bool UrlOk(Uri uri)
    {
        if (uri.UserInfo.Length > 0 || uri.Fragment.Length > 0) return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        if (uri.Scheme != Uri.UriSchemeHttp) return false;
        var host = uri.Host.Trim('[', ']');
        if (host == "localhost" || !host.Contains('.') && !host.Contains(':')) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31);
    }

    public int UpdatesOpen(string? person) => person is null ? 0 : Reader(person).UpdatesOpen;
    public ValueTask<HostReading<HostSummary>> Hosts(string? person) => Reader(person).Hosts();
    public ValueTask<PerformanceData?> Performance(string? person, string hostId) => Reader(person).Performance(hostId);
    public ValueTask<HostReading<ProcessInfo>> Processes(string? person, string hostId) => Reader(person).Processes(hostId);
    public ValueTask<Sample?> Sample(string? person, string hostId) => Reader(person).Sample(hostId);
    public ValueTask<HostReading<MachineService>> Services(string? person, string hostId) => Reader(person).Services(hostId);
    public ValueTask<IReadOnlyList<HostUpdates>> Updates(string? person) => Reader(person).Updates();
    public ValueTask<OverviewData> Overview(string? person) => Reader(person).Overview();
    public ValueTask<ActionOutcome?> Power(string? person, string hostId, ActionKind kind) => Reader(person).Power(hostId, kind);
    public ValueTask<ActionOutcome?> ControlService(string? person, string hostId, ActionKind kind, string unit) => Reader(person).ControlService(hostId, kind, unit);
}

/// <summary>What one person reads: their machines, their readings kept in memory, their curves. One per JulOS person (<see cref="JulosHosts"/> makes them), so no cache is shared between two people.</summary>
internal sealed class JulosReader : IDisposable
{
    private const int Points = 60, MaxBody = 700_000, MaxTracked = 4000;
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

    private Snapshot? _snap;
    private readonly Dictionary<string, Dictionary<string, List<double>>> _series = [];
    private readonly Dictionary<string, (DateTimeOffset At, long Rx, long Tx)> _net = [];
    private readonly Dictionary<string, (DateTimeOffset At, HostReading<ProcessInfo> Reading)> _procs = [];
    private readonly Dictionary<string, (DateTimeOffset At, HostReading<MachineService> Reading)> _services = [];
    private readonly Dictionary<string, (DateTimeOffset At, HostUpdates Updates)> _updates = [];
    private readonly HashSet<string> _updating = [];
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

    /// <summary>What JulOS said: its HTTP status and the JSON (the JSON is null when there was none or it was no JSON); <see cref="Reached"/> is false when nothing came back at all.</summary>
    private readonly record struct Reply(bool Reached, int Status, JsonElement Body)
    {
        public string Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
    }

    private async Task<Reply> Send(HubDoor door, string sub, HttpMethod method, string path, object? body, TimeSpan limit, CancellationToken ct)
    {
        if (!Uri.TryCreate(door.Base.TrimEnd('/') + path, UriKind.Absolute, out var uri) || !JulosHosts.UrlOk(uri)) return default;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", door.Key);
            request.Headers.TryAddWithoutValidation("X-JulOS-Person", sub);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > MaxBody) return new(true, (int)response.StatusCode, default);
            }
            JsonElement json = default;
            if (buffer.Length > 0)
                try { json = JsonDocument.Parse(buffer.ToArray()).RootElement.Clone(); } catch (JsonException) { }
            return new(true, (int)response.StatusCode, json);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            return default;
        }
    }

    /// <summary>The problem a JulOS answer (not the agent's own) stands for; None for 200.</summary>
    private static HostProblem OfReply(Reply r) => !r.Reached ? HostProblem.Away : r.Status switch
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
        if (!door.Ready) return (null, null, HostProblem.NotPermitted);
        var sub = _sub;
        return sub is null ? (null, null, HostProblem.NoPerson) : (door, sub, HostProblem.None);
    }

    private async ValueTask<Snapshot> Current(CancellationToken ct = default)
    {
        var snap = _snap;
        if (snap is not null && _time.GetUtcNow() - snap.At < SnapshotKeep) return snap;
        await _gate.WaitAsync(ct);
        try
        {
            snap = _snap;
            if (snap is not null && _time.GetUtcNow() - snap.At < SnapshotKeep) return snap;
            return _snap = await Build(ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<Snapshot> Build(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        _round = [];
        try { return await BuildRound(now, ct); }
        finally { _warned = _round; }
    }

    private async Task<Snapshot> BuildRound(DateTimeOffset now, CancellationToken ct)
    {
        var (door, sub, problem) = await Connection(ct);
        if (door is null || sub is null) return new(now, problem, []);
        var list = await Send(door, sub, HttpMethod.Get, "/api/hosts/v1", null, TimeSpan.FromSeconds(10), ct);
        if (OfReply(list) is var listed && listed != HostProblem.None)
        {
            Warn(listed);
            return new(now, listed is HostProblem.Unreadable or HostProblem.NoAgent or HostProblem.Offline ? HostProblem.Away : listed, []);
        }
        var hosts = AgentMap.DoorHosts(list.Body);
        if (hosts.Count == 0) return new(now, HostProblem.NoHosts, []);

        // sysinfo of every online agent, together; an update check of a machine that has none yet runs beside it (the first page waits for it once, later ones read the memory)
        var sys = await Task.WhenAll(hosts.Select(h => h.Agent is { Online: true } ? Ask(door, sub, h.Id, "/v1/host/sysinfo", 10, ct) : Task.FromResult<(HostProblem, JsonElement)>((HostProblem.None, default))));
        var machines = new List<Machine>();
        var fetchUpdates = new List<Task>();
        for (var i = 0; i < hosts.Count; i++)
        {
            var h = hosts[i];
            var (p, body) = sys[i];
            var offline = h.Agent is null ? HostProblem.NoAgent : !h.Agent.Online ? HostProblem.Offline : p;
            AgentSys? info = offline == HostProblem.None ? AgentMap.Sys(body) : null;
            if (offline != HostProblem.None) Warn(offline, i);
            machines.Add(MakeMachine(h, info, offline, now));
            if (info is not null && NeedsUpdates(h.Id)) fetchUpdates.Add(RefreshUpdates(door, sub, machines[^1], ct));
            else if (info is not null && Stale(h.Id)) _ = RefreshQuietly(door, sub, machines[^1]);
        }
        if (fetchUpdates.Count > 0) await Task.WhenAll(fetchUpdates);
        // the summaries carry the open updates: made again now that the readings are in
        var final = machines.Select(m => m with { Summary = WithUpdates(m.Summary, m.Door.Id) }).ToList();
        _updatesOpen = final.Sum(m => m.Summary.UpdatesOpen);
        return new(now, HostProblem.None, final);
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
        return new(h, sys, HostProblem.None, netIn, netOut, Summary(h, sys, 0, 0, false));
    }

    private static HostSummary Down(AgentMap.DoorHost h, HostProblem problem) =>
        new(h.Id, h.Name, HostState.Down, h.Os ?? "", "", 0, 0, 0, 0, 0, 0, 0, 0, 0, false, [], [], problem);

    private HostSummary Summary(AgentMap.DoorHost h, AgentSys s, int updates, int security, bool reboot)
    {
        const double Gb = 1024.0 * 1024 * 1024;
        var root = s.Root;
        var memGb = s.MemTotal / Gb;
        var cpu = Math.Round(s.CpuNow, 1);
        var warn = cpu >= 90 || s.MemUsedPercent >= 90 || root is { Percent: >= 95 };
        return new(h.Id, h.Name, warn ? HostState.Warn : HostState.On, s.Os.Length > 0 ? s.Os : h.Os ?? "", s.Kernel, s.Cpus, Math.Round(memGb, 1), Math.Round((s.MemTotal - s.MemAvailable) / Gb, 1),
            root is null ? 0 : Math.Round(root.TotalBytes / Gb, 0), root is null ? 0 : Math.Round(root.FreeBytes / Gb, 0), (int)(s.UptimeSeconds / 86400), cpu, updates, security, reboot || s.RebootRequired || s.NewKernel is { Length: > 0 },
            Series(h.Id, "cpu"), Series(h.Id, "mem"));
    }

    private HostSummary WithUpdates(HostSummary summary, string id)
    {
        lock (_state)
            return _updates.TryGetValue(id, out var u) && summary.Problem == HostProblem.None
                ? summary with { UpdatesOpen = u.Updates.Open, UpdatesSecurity = u.Updates.Security, }
                : summary;
    }

    private Machine? Find(Snapshot snap, string hostId) => snap.Machines.FirstOrDefault(m => m.Door.Id == hostId);

    public async ValueTask<HostReading<HostSummary>> Hosts()
    {
        var snap = await Current();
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
            var (problem, body) = await Ask(door, sub, m.Door.Id, "/v1/host/updates", 60, ct);
            lock (_state)
                _updates[m.Door.Id] = (_time.GetUtcNow(), problem == HostProblem.None
                    ? AgentMap.Updates(m.Door, m.Summary.State, m.Sys, body)
                    : new HostUpdates(m.Door.Id, m.Door.Name, m.Summary.State, AgentMap.CopyOf(m.Sys), 0, 0, false, [], problem));
        }
        finally { lock (_state) _updating.Remove(m.Door.Id); }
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
            lock (_state) result.Add(_updates.TryGetValue(m.Door.Id, out var u) ? u.Updates with { State = m.Summary.State, Name = m.Door.Name } : new(m.Door.Id, m.Door.Name, m.Summary.State, CopyKind.Unknown, 0, 0, false, [], HostProblem.Unreadable));
        }
        _updatesOpen = result.Sum(u => u.Open);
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
        var snap = await Current();
        if (Find(snap, hostId) is not { } m) return HostReading<ProcessInfo>.Failed(snap.Problem);
        if (m.Problem != HostProblem.None) return HostReading<ProcessInfo>.Failed(m.Problem);
        if (m.Door.Agent is { } agent && !AgentMap.VersionAtLeast(agent.Version, JulosHosts.FirstVersionWithProcesses)) return HostReading<ProcessInfo>.Failed(HostProblem.TooOld);
        lock (_state) if (_procs.TryGetValue(hostId, out var kept) && _time.GetUtcNow() - kept.At < ProcessKeep) return kept.Reading;
        var (door, sub, problem) = await Connection(default);
        if (door is null || sub is null) return HostReading<ProcessInfo>.Failed(problem);
        var (p, body) = await Ask(door, sub, hostId, "/v1/host/processes", 20, default);
        var reading = p != HostProblem.None ? HostReading<ProcessInfo>.Failed(p) : HostReading<ProcessInfo>.Of(AgentMap.Processes(body, _time.GetUtcNow(), (pid, start, cpu) => TrackPid(hostId, pid, start, cpu)));
        lock (_state) _procs[hostId] = (_time.GetUtcNow(), reading);
        return reading;
    }

    public async ValueTask<HostReading<MachineService>> Services(string hostId)
    {
        var snap = await Current();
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

    // ---- the actions -----------------------------------------------------------------------------------------------------------------------------

    /// <summary>The agent's answer to an action, as a problem. 200 is done; 403 is the agent's own refusal (its permission file does not hold the word); 404 <c>unbekannt</c> an agent that does not know the path; anything else (busy, a protected or unknown service, a failed helper) an answer that did not do it.</summary>
    private static HostProblem OfAction(Reply r)
    {
        if (OfReply(r) is var problem && problem != HostProblem.None) return problem;
        var body = r.Body;
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("status", out var st) || st.ValueKind != JsonValueKind.Number || !st.TryGetInt32(out var inner)) return HostProblem.Unreadable;
        var answer = body.TryGetProperty("body", out var b) ? b : default;
        return inner switch
        {
            200 => answer.ValueKind == JsonValueKind.Object ? HostProblem.None : HostProblem.Unreadable,
            403 => HostProblem.NotPermitted,
            404 when answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String && err.GetString() == "unbekannt" => HostProblem.TooOld,
            _ => HostProblem.Unreadable,
        };
    }

    /// <summary>
    /// One action on a machine of this person: <c>POST</c> to the agent's path through the agent door, with the one-time job number the agent asks of every action (32 hex digits: a repeated request does nothing twice) and, for a service, its unit.
    /// Null, with nothing sent, for an id that is not in this person's list (DATA-03); the problem of the list (no JulOS, no person, not permitted) or of the machine (no agent, off) when there is one.
    /// </summary>
    private async ValueTask<ActionOutcome?> Do(string hostId, string agentPath, string? unit, int seconds)
    {
        var snap = await Current();
        if (snap.Problem != HostProblem.None) return new(snap.Problem);
        if (Find(snap, hostId) is not { } m) return null;
        if (m.Problem != HostProblem.None) return new(m.Problem);
        var (door, sub, problem) = await Connection(default);
        if (door is null || sub is null) return new(problem);
        var job = Guid.NewGuid().ToString("N");
        object body = unit is null ? new { job } : new { job, unit };
        var reply = await Send(door, sub, HttpMethod.Post, "/api/agent/v1/hosts/" + hostId + "/request", new { method = "POST", path = agentPath, body, timeout = seconds }, TimeSpan.FromSeconds(seconds + 5), default);
        var result = OfAction(reply);
        // the word and the number of the machine in the list, nothing else (no unit, no person, no answer)
        if (result != HostProblem.None) _log.LogWarning("JulOS action: {Problem}", result);
        if (unit is not null) lock (_state) _services.Remove(hostId);        // the list of services shows what the action made of it
        return new(result);
    }

    public ValueTask<ActionOutcome?> Power(string hostId, ActionKind kind) =>
        kind is ActionKind.Reboot or ActionKind.Poweroff ? Do(hostId, kind == ActionKind.Reboot ? "/v1/host/reboot" : "/v1/host/poweroff", null, 30) : new((ActionOutcome?)null);

    public ValueTask<ActionOutcome?> ControlService(string hostId, ActionKind kind, string unit) =>
        ActionKinds.IsService(kind) && ActionInput.UnitOk(unit) ? Do(hostId, "/v1/host/service/" + ActionKinds.Word(kind), unit, 120) : new((ActionOutcome?)null);

    // ---- what the pages show ---------------------------------------------------------------------------------------------------------------------

    public async ValueTask<Sample?> Sample(string hostId)
    {
        var snap = await Current();
        if (Find(snap, hostId) is not { Sys: { } s } m) return null;
        var minute = _time.GetUtcNow();
        minute = new DateTimeOffset(minute.Year, minute.Month, minute.Day, minute.Hour, minute.Minute, 0, TimeSpan.Zero);
        return new(hostId, minute, 1, Math.Round(s.CpuNow, 2), Math.Round(s.MemUsedPercent, 2), 0, 0, m.NetIn, m.NetOut, s.Temps.Count > 0 ? s.Temps.Max(t => t.C) : null);
    }

    public async ValueTask<PerformanceData?> Performance(string hostId)
    {
        var snap = await Current();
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

    public async ValueTask<OverviewData> Overview()
    {
        var snap = await Current();
        if (snap.Problem != HostProblem.None) return new([], [], [], -1, snap.Problem);
        var hosts = snap.Machines.Select(m => m.Summary).ToList();
        var must = new List<AttentionItem>();
        var risky = new List<AttentionItem>();
        foreach (var m in snap.Machines.Where(m => m.Sys is not null))
        {
            var h = m.Summary;
            if (h.Cpu >= 90)
            {
                string subject;
                lock (_state) subject = _procs.TryGetValue(h.Id, out var p) ? p.Reading.Rows.OrderByDescending(x => x.Cpu).FirstOrDefault()?.Name ?? "" : "";
                must.Add(new("cpuhigh", true, "flame", h.Name, subject, (int)Math.Round(h.Cpu), 90, "/prozesse?host=" + h.Id, "attn.see_processes"));
            }
            foreach (var d in m.Sys!.Disks.Where(d => d.Percent >= 90))
                must.Add(new("diskfull", true, "disk", h.Name, d.Mount, (int)Math.Round(d.Percent), 0, "/leistung?host=" + h.Id, "attn.see_disks"));
            if (h.MemPercent >= 90) risky.Add(new("memhigh", false, "memory", h.Name, "", (int)Math.Round(h.MemPercent), 0, "/leistung?host=" + h.Id + "&tile=mem", "attn.see_performance"));
        }
        var security = hosts.Sum(h => h.UpdatesSecurity);
        if (security > 0) must.Add(new("security", false, "shield", "", "", security, 0, "/updates", "attn.see_updates"));
        foreach (var m in snap.Machines.Where(m => m.Summary.NeedsReboot))
            must.Add(new(m.Sys?.NewKernel is { Length: > 0 } ? "reboot" : "rebootneeded", false, "refresh", m.Door.Name, m.Sys?.NewKernel ?? "", 0, 0, "/updates", "attn.restart"));
        foreach (var m in snap.Machines.Where(m => m.Problem != HostProblem.None))
            risky.Add(new("down", false, "power", m.Door.Name, ProblemView.Word(m.Problem), 0, 0, "/leistung?host=" + m.Door.Id, "attn.see"));
        return new(hosts, must, risky, -1);
    }
}
