using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Rechner.Tests;

/// <summary>
/// A small JulOS for the tests: the hosts door and the agent door of its documents (HOSTS-DOOR.md, AGENT-DOOR.md) on a loopback port, answering what the test sets. It checks the key and the person's header the way the real doors do (401 for a wrong key),
/// keeps every request it got (without ever keeping a key), and can fail on purpose: a status and a code for the hosts door, for a whole machine, or an answer of the agent itself (its own status inside the 200).
/// </summary>
internal sealed class FakeJulos : IAsyncDisposable
{
    public const string Key = "fake-julos-key-0000", Sub = "person-sub-0001", PersonHeader = "X-JulOS-Person";
    public const string Heim = "00000000-0000-7000-8000-0000000000b1", Spare = "00000000-0000-7000-8000-0000000000b3", Old = "00000000-0000-7000-8000-0000000000b4", Off = "00000000-0000-7000-8000-0000000000b5";

    public sealed record Seen(string Method, string Path, string? AgentPath, string? Person, bool KeyOk);

    private WebApplication _app = null!;
    private readonly List<Seen> _seen = [];
    private readonly Dictionary<(string Host, string Path), (int Status, string Body)> _agent = [];
    private readonly Dictionary<string, (int Status, string Code)> _machineFails = [];

    private readonly Dictionary<(string Host, string Path), (int Status, string Code)> _pathFails = [];
    private readonly Dictionary<(string Host, string Path), (int Status, string Body)> _orderAnswers = [];

    /// <summary>What the agent answers to a writing request of this path, when it differs from what it says to a read.</summary>
    public void SetOrder(string host, string path, int status, string body) { lock (_seen) _orderAnswers[(host, path)] = (status, body); }

    /// <summary>The writing requests that reached an agent, in order: the machine, the path and the body.</summary>
    public List<(string Host, string Path, JsonElement Body)> Orders { get; } = [];

    /// <summary>The agent door answers this path of this machine with an error of its own (the rest works).</summary>
    public void FailPath(string host, string path, int status, string code) { lock (_seen) _pathFails[(host, path)] = (status, code); }

    /// <summary>The agent's job list with one job.</summary>
    public static string JobsJson(string job, string state, int done = 0, int total = 3, string result = "null") =>
        "{\"jobs\":[{\"job\":\"" + job + "\",\"action\":\"updates.install\",\"state\":\"" + state + "\",\"done\":" + done + ",\"total\":" + total + ",\"result\":" + result + "}]}";

    public string Url { get; private set; } = "";

    /// <summary>The JSON the hosts door answers (an object with <c>hosts</c>); changed by a test to make another list.</summary>
    public string HostsJson { get; set; } = DefaultHosts;

    /// <summary>When set, the hosts door answers this status and code (the error shape of the doors) instead of the list.</summary>
    public (int Status, string Code)? HostsFail { get; set; }

    /// <summary>The list of machines of one more person (by <c>sub</c>): what JulOS assigns to them. The person of <see cref="Sub"/> has <see cref="HostsJson"/>.</summary>
    public Dictionary<string, string> HostsOf { get; } = [];

    private string? ListFor(string? sub) => sub == Sub ? HostsJson : sub is not null && HostsOf.TryGetValue(sub, out var json) ? json : null;

    private bool Owns(string? sub, string host) => ListFor(sub) is { } json && json.Contains("\"" + host + "\"");

    // ---- the updates door (docs/UPDATES-DOOR.md) -------------------------------------------------------------------------------------------

    public const string JobId = "00000000-0000-7000-8000-0000000000c1";

    /// <summary>What the updates door lists; null is an older JulOS (no door: 404 without a code).</summary>
    public string? UpdatesList { get; set; } = DefaultUpdates;

    /// <summary>The job the door answers for <see cref="JobId"/>.</summary>
    public string Job { get; set; } = JobJson("running", "running");

    /// <summary>When set, the start door answers this status and code.</summary>
    public Dictionary<string, (int Status, string Code)> StartFails { get; } = [];

    /// <summary>The ids of the orders that reached the start door, in order.</summary>
    public List<string> Started { get; } = [];

    public const string DefaultUpdates = """
        {"items":[
          {"id":"julos","kind":"julos","machine":"JulOS","app":"julos","name":"JulOS","from":"1.0.1","to":"1.0.2","security":false,"restart":true,"state":"ready","startable":false},
          {"id":"app:todo","kind":"app","machine":"JulOS","app":"todo","name":"Todo","from":"1.3.0","to":"1.3.1","security":false,"restart":true,"state":"ready","startable":true},
          {"id":"app:notes","kind":"app","machine":"JulOS","app":"notes","name":"Notes","from":"2.0.0","to":"2.1.0","security":false,"restart":true,"state":"ready"},
          {"id":"agent:00000000-0000-7000-8000-0000000000b1","kind":"agent","machineId":"00000000-0000-7000-8000-0000000000b1","machine":"Server","name":"JulOS agent","from":"0.14.0","to":"0.15.0","security":false,"restart":true,"size":48210,"state":"ready","startable":true}
        ],"checkedAt":"2026-12-22T10:00:00.0000000+00:00"}
        """;

    /// <summary>A job of the five steps: the third step in <paramref name="third"/> state, the outcome (running is null).</summary>
    public static string JobJson(string third, string outcome, string code = "ok")
    {
        static string Step(string key, string state, params string[] lines) =>
            "{\"key\":\"" + key + "\",\"state\":\"" + state + "\",\"lines\":[" + string.Join(",", lines.Select((l, i) => "{\"key\":\"" + l + "\",\"text\":\"door " + l + "\",\"state\":\"" + (state == "running" && i > 0 ? "wait" : state) + "\"}")) + "]"
            + (state == "wait" ? "" : ",\"startedAt\":\"2026-12-22T10:00:01.0000000+00:00\"") + "}";
        return "{\"id\":\"" + JobId + "\",\"item\":\"app:todo\",\"steps\":[" + string.Join(",",
                Step("backup", "done", "keep", "data"), Step("download", "done", "catalog", "image"), Step("install", third, "save", "check"), Step("restart", "wait", "start", "healthy"), Step("check", "wait", "address", "mystery"))
            + "],\"outcome\":" + (outcome == "running" ? "null" : "\"" + outcome + "\",\"code\":\"" + code + "\"") + ",\"fraction\":0.5}";
    }

    private IResult UpdatesDoor(HttpRequest r)
    {
        lock (_seen) _seen.Add(new("GET", r.Path, null, r.Headers[PersonHeader], Authorised(r)));
        if (UpdatesList is null) return Results.StatusCode(404);
        if (!Authorised(r) || !Granted.Contains(HubDoor.Updates)) return Results.StatusCode(401);
        if (ListFor(r.Headers[PersonHeader]) is null) return Error(404, "unknown_person");
        return Results.Content(r.Headers[PersonHeader] == Sub ? UpdatesList : "{\"items\":[],\"checkedAt\":null}", "application/json");
    }

    private async Task<IResult> StartDoor(HttpRequest r)
    {
        using var doc = await JsonDocument.ParseAsync(r.Body);
        var id = doc.RootElement.GetProperty("id").GetString()!;
        lock (_seen) _seen.Add(new("POST", r.Path, id, r.Headers[PersonHeader], Authorised(r)));
        if (!Authorised(r) || !Granted.Contains(HubDoor.Updates)) return Results.StatusCode(401);
        if (StartFails.TryGetValue(id, out var f)) return Error(f.Status, f.Code);
        lock (_seen) Started.Add(id);
        return Results.Content("{\"jobId\":\"" + JobId + "\"}", "application/json");
    }

    private IResult JobDoor(HttpRequest r, string id)
    {
        lock (_seen) _seen.Add(new("GET", r.Path, null, r.Headers[PersonHeader], Authorised(r)));
        if (!Authorised(r) || !Granted.Contains(HubDoor.Updates)) return Results.StatusCode(401);
        return r.Headers[PersonHeader] == Sub && id == JobId ? Results.Content(Job, "application/json") : Error(404, "not_found");
    }

    public IReadOnlyList<Seen> Requests { get { lock (_seen) return [.. _seen]; } }

    public const string DefaultHosts = """
        {"hosts":[
          {"id":"00000000-0000-7000-8000-0000000000b1","name":"Server","hostname":"server.example.com","os":"Debian 13","agent":{"online":true,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo","updates","services"],"lastSeen":"2026-12-07T10:00:00Z"}},
          {"id":"00000000-0000-7000-8000-0000000000b3","name":"Spare","hostname":null,"os":null,"agent":null},
          {"id":"00000000-0000-7000-8000-0000000000b4","name":"Old one","hostname":"old.example.com","os":"Debian 11","agent":{"online":true,"version":"0.13.0","platform":"linux","kind":"server","caps":["host","sysinfo"],"lastSeen":"2026-12-07T10:00:00Z"}},
          {"id":"00000000-0000-7000-8000-0000000000b5","name":"Sleeper","hostname":"sleep.example.com","os":"Debian 12","agent":{"online":false,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo"],"lastSeen":"2026-12-06T10:00:00Z"}}
        ]}
        """;

    public const string SysinfoJson = """
        {"hostname":"server","os":"Debian GNU/Linux 13","kernel":"6.12.5","uptimeSeconds":864000,"load":[0.8,0.9,0.7],"cpuCount":4,"cpuPercent":42.5,"cpuCores":[10.0,20.0,70.5,69.5],
         "memory":{"totalBytes":8589934592,"availableBytes":4294967296,"swapTotalBytes":0,"swapFreeBytes":0},
         "disks":[{"mount":"/","fs":"btrfs","totalBytes":500000000000,"usedBytes":200000000000,"freeBytes":300000000000,"percent":40.0},{"mount":"/backup","fs":"ext4","totalBytes":1000000000000,"usedBytes":930000000000,"freeBytes":70000000000,"percent":93.0}],
         "network":[{"iface":"eth0","rxBytes":1000000,"txBytes":500000}],"temps":[{"label":"cpu","c":55}],"rebootRequired":false,"newKernel":null}
        """;

    // two sshd logins: the second one of a person; a container's shim with its process; cron with a job
    public const string ProcessesJson = """
        {"processes":[
          {"pid":1,"ppid":0,"name":"systemd","user":"root","state":"S","cpu":0.0,"rss":12582912,"threads":1,"start":1700000000,"nice":0,"cmd":"/sbin/init"},
          {"pid":2,"ppid":0,"name":"kthreadd","user":"root","state":"S","cpu":0.0,"rss":0,"threads":1,"start":1700000000,"nice":0,"cmd":""},
          {"pid":3,"ppid":2,"name":"rcu_gp","user":"root","state":"I","cpu":0.0,"rss":0,"threads":1,"start":1700000000,"nice":0,"cmd":""},
          {"pid":800,"ppid":1,"name":"sshd","user":"root","state":"S","cpu":0.1,"rss":9437184,"threads":1,"start":1700000100,"nice":0,"cmd":"sshd: /usr/sbin/sshd -D"},
          {"pid":4100,"ppid":800,"name":"sshd","user":"root","state":"S","cpu":0.0,"rss":9437184,"threads":1,"start":1700000200,"nice":0,"cmd":"sshd: ada [priv]"},
          {"pid":4110,"ppid":4100,"name":"sshd","user":"ada","state":"S","cpu":0.0,"rss":6291456,"threads":1,"start":1700000200,"nice":0,"cmd":"sshd: ada@pts/0"},
          {"pid":4111,"ppid":4110,"name":"bash","user":"ada","state":"S","cpu":0.0,"rss":6291456,"threads":1,"start":1700000210,"nice":0,"cmd":"-bash"},
          {"pid":4120,"ppid":4111,"name":"curl","user":"ada","state":"R","cpu":55.5,"rss":1048576,"threads":2,"start":1700000300,"nice":5,"cmd":"curl -u ada:hunter2 https://example.com/upload"},
          {"pid":3410,"ppid":1,"name":"containerd-shim-runc-v2","user":"root","state":"S","cpu":0.0,"rss":14680064,"threads":11,"start":1700000400,"nice":0,"cmd":"/usr/bin/containerd-shim-runc-v2 -namespace moby -id 0123456789abcdef0123456789abcdef"},
          {"pid":2210,"ppid":3410,"name":"dotnet","user":"app","state":"R","cpu":8.4,"rss":641728512,"threads":38,"start":1700000410,"nice":0,"cmd":"dotnet App.dll"},
          {"pid":655,"ppid":1,"name":"cron","user":"root","state":"S","cpu":0.0,"rss":3145728,"threads":1,"start":1700000100,"nice":0,"cmd":"/usr/sbin/cron -f"},
          {"pid":9981,"ppid":655,"name":"backup-job","user":"root","state":"D","cpu":0.0,"rss":56623104,"threads":2,"start":1700000500,"nice":0,"cmd":"/usr/local/bin/backup-job --to /backup"},
          {"pid":702,"ppid":1,"name":"rsyslogd","user":"syslog","state":"Z","cpu":0.0,"rss":0,"threads":0,"start":1700000100,"nice":0,"cmd":""}
        ],"count":13,"truncated":false,"windowMs":400}
        """;

    public const string UnitsJson = """
        {"units":[{"unit":"ssh.service","active":"active","sub":"running","description":"OpenBSD Secure Shell server"},{"unit":"rsyslog.service","active":"failed","sub":"failed","description":"System Logging Service"},
                  {"unit":"cron.service","active":"active","sub":"running","description":"Regular background program processing daemon"},{"unit":"apt-daily.service","active":"inactive","sub":"dead","description":"Daily apt download activities"},
                  {"unit":"wpa.service","active":"activating","sub":"start","description":"WPA"}],"count":5,"truncated":false}
        """;

    public const string UpdatesJson = """
        {"manager":"apt","count":3,"security":1,"packages":[{"name":"openssl","from":"3.5.1-1","to":"3.5.1-1+deb13u1","security":true,"new":false},{"name":"linux-image-amd64","from":"6.12.5-1","to":"6.12.6-1","security":false,"new":false},{"name":"curl","from":"8.14.1-2","to":"8.14.1-3","security":false,"new":false}]}
        """;

    public static FakeJulos Start() => StartAsync().GetAwaiter().GetResult();

    private static async Task<FakeJulos> StartAsync()
    {
        var fake = new FakeJulos();
        fake.SetAgent(Heim, "/v1/host/sysinfo", 200, SysinfoJson);
        fake.SetAgent(Heim, "/v1/host/processes", 200, ProcessesJson);
        fake.SetAgent(Heim, "/v1/host/units", 200, UnitsJson);
        fake.SetAgent(Heim, "/v1/host/updates", 200, UpdatesJson);
        fake.SetAgent(Heim, "/v1/host/docker", 200, """{"available":true,"containers":[],"truncated":false}""");
        fake.SetAgent(Old, "/v1/host/sysinfo", 200, SysinfoJson.Replace("\"cpuPercent\":42.5,\"cpuCores\":[10.0,20.0,70.5,69.5],", ""));
        fake.SetAgent(Old, "/v1/host/processes", 404, """{"error":"unbekannt"}""");
        fake.SetAgent(Old, "/v1/host/updates", 200, """{"manager":"apt","count":0,"security":0,"packages":[]}""");
        fake.SetAgent(Old, "/v1/host/units", 200, """{"units":[]}""");
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        fake._app = builder.Build();
        fake._app.MapGet("/api/hosts/v1", fake.HostsDoor);
        fake._app.MapPost("/api/agent/v1/hosts/{id}/request", fake.AgentDoor);
        fake._app.MapGet("/api/updates/v1", fake.UpdatesDoor);
        fake._app.MapPost("/api/updates/v1/start", fake.StartDoor);
        fake._app.MapGet("/api/updates/v1/jobs/{id}", fake.JobDoor);
        await fake._app.StartAsync();
        fake.Url = fake._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        return fake;
    }

    /// <summary>What the agent of a machine answers to a path: its own status and its JSON body (forwarded blindly, as the real door does).</summary>
    public void SetAgent(string host, string path, int status, string body) { lock (_seen) _agent[(host, path)] = (status, body); }

    /// <summary>The agent door answers this machine with an error of its own (409 no_agent, 409 agent_offline, 504 agent_timeout ...).</summary>
    public void FailMachine(string host, int status, string code) { lock (_seen) _machineFails[host] = (status, code); }

    private static IResult Error(int status, string code) => Results.Json(new { error = new { code, message = "x" } }, statusCode: status);

    /// <summary>The rights JulOS holds for the key NOW; the owner may add one after the connect. A door answers 401 without its right, as JulOS does.</summary>
    public IReadOnlyList<string> Granted { get; set; } = [HubDoor.Hosts, HubDoor.Agent, HubDoor.Updates];

    private bool Authorised(HttpRequest r)
    {
        var ok = r.Headers.Authorization == "Bearer " + Key;
        return ok;
    }

    private IResult HostsDoor(HttpRequest r)
    {
        lock (_seen) _seen.Add(new("GET", r.Path, null, r.Headers[PersonHeader], Authorised(r)));
        if (!Authorised(r) || !Granted.Contains(HubDoor.Hosts)) return Results.StatusCode(401);
        if (ListFor(r.Headers[PersonHeader]) is not { } list) return Error(404, "unknown_person");
        if (HostsFail is { } f) return f.Status == 401 ? Results.StatusCode(401) : Error(f.Status, f.Code);
        return Results.Content(list, "application/json");
    }

    private async Task<IResult> AgentDoor(HttpRequest r, string id)
    {
        using var doc = await JsonDocument.ParseAsync(r.Body);
        var path = doc.RootElement.GetProperty("path").GetString()!;
        lock (_seen) _seen.Add(new("POST", r.Path, path, r.Headers[PersonHeader], Authorised(r)));
        if (!Authorised(r) || !Granted.Contains(HubDoor.Agent)) return Results.StatusCode(401);
        if (ListFor(r.Headers[PersonHeader]) is null) return Error(404, "unknown_person");
        if (!Owns(r.Headers[PersonHeader], id)) return Error(404, "unknown_host");
        if (doc.RootElement.GetProperty("method").GetString() == "POST")
        {
            lock (_seen)
            {
                Orders.Add((id, path, doc.RootElement.GetProperty("body").Clone()));
                if (_pathFails.TryGetValue((id, path), out var no)) return Error(no.Status, no.Code);
            }
        }
        (int Status, string Code)? fail;
        (int Status, string Body) answer;
        var writes = doc.RootElement.GetProperty("method").GetString() == "POST";
        lock (_seen) { fail = _machineFails.TryGetValue(id, out var f) ? f : null; if (!writes || !_orderAnswers.TryGetValue((id, path), out answer)) _agent.TryGetValue((id, path), out answer); }
        if (fail is { } ff) return Error(ff.Status, ff.Code);
        // as the real door routes (AgentRoute): only /v1/host/* goes to the system service, everything else to a session agent, which these machines do not have
        if (answer.Body is null && !path.StartsWith("/v1/host/", StringComparison.Ordinal)) return Error(409, "no_agent");
        if (answer.Body is null) return Results.Json(new { status = 404, body = new { error = "unbekannt" } });
        return Results.Content("{\"status\":" + answer.Status + ",\"body\":" + answer.Body + "}", "application/json");
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

/// <summary>The connection to the fake JulOS: ready (both rights) unless a test says otherwise; <c>Door = null</c> is no connection.</summary>
internal sealed class FakeLink(FakeJulos julos) : IHubLink
{
    /// <summary>The rights of the key, held by JulOS and not by this app.</summary>
    public IReadOnlyList<string> Scopes { get => julos.Granted; set => julos.Granted = value; }
    public bool Connected { get; set; } = true;
    public string Key { get; set; } = FakeJulos.Key;
    public string? BaseUrl { get; set; }

    public ValueTask<HubDoor?> Open(CancellationToken ct = default) => new(Connected ? new HubDoor(BaseUrl ?? julos.Url, Key) { Site = Site } : null);
    public string? Site { get; set; }
}

/// <summary>The JulOS persons of the app's people: <see cref="Value"/> for everybody, or one <c>sub</c> per person in <see cref="ByUser"/> (null: signed in without JulOS).</summary>
internal sealed class FakePerson(string? sub = FakeJulos.Sub) : IHubPerson
{
    public string? Value { get; set; } = sub;
    public Dictionary<Guid, string?> ByUser { get; } = [];
    public ValueTask<string?> Sub(Guid userId, Base.Data.SqlScope sql, CancellationToken ct = default) => new(Known(userId));
    public ValueTask<string?> SubOwn(Guid userId, CancellationToken ct = default) => new(Known(userId));
    public string? Known(Guid userId) => ByUser.TryGetValue(userId, out var s) ? s : Value;
    public ValueTask<IReadOnlyList<(Guid User, string Sub)>> Users(CancellationToken ct = default) => new([.. ByUser.Where(u => u.Value is not null).Select(u => (u.Key, u.Value!)).Append((Guid.Empty, Value ?? "")).Where(u => u.Item2.Length > 0)]);
    public ValueTask<IReadOnlyList<string>> All(CancellationToken ct = default) => new([.. ByUser.Values.Append(Value).Where(v => v is not null).Select(v => v!).Distinct()]);
}
