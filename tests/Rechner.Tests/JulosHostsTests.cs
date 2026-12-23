using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rechner.Hosts;

namespace Rechner.Tests;

/// <summary>
/// JulosHosts against a made-up JulOS (<see cref="FakeJulos"/>) on a loopback port: the mapping of what the agents answer into the app's records, and every state in which a reading cannot be had. No database: the source needs only the two doors.
/// </summary>
public sealed class JulosHostsTests : IAsyncLifetime
{
    sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    sealed class Capture : ILogger<JulosHosts>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception) + exception);
    }

    static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1700003600);

    FakeJulos _julos = null!;
    FakeLink _link = null!;
    FakePerson _person = null!;
    Clock _clock = null!;
    Capture _log = null!;

    public ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _link = new FakeLink(_julos);
        _person = new FakePerson();
        _clock = new Clock(T0);
        _log = new Capture();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _julos.DisposeAsync();

    JulosHosts Source() => new(_link, _clock, _log);

    // ---- the machines -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_list_and_the_sysinfo_become_machines()
    {
        using var source = Source();
        var read = await source.Hosts(FakeJulos.Sub);
        Assert.Equal(HostProblem.None, read.Problem);
        Assert.Equal(["Server", "Spare", "Old one", "Sleeper"], read.Rows.Select(h => h.Name));
        var server = read.Rows[0];
        Assert.Equal(FakeJulos.Heim, server.Id);
        Assert.True(server.Online);
        Assert.Equal("Debian GNU/Linux 13", server.Os);
        Assert.Equal("6.12.5", server.Kernel);
        Assert.Equal(4, server.Cores);
        Assert.Equal(42.5, server.Cpu);
        Assert.Equal(8, server.MemTotalGb);
        Assert.Equal(4, server.MemUsedGb);
        Assert.Equal(279, server.DiskFreeGb);                                                       // 300 000 000 000 bytes in GiB
        Assert.Equal(10, server.UptimeDays);
        Assert.Equal(3, server.UpdatesOpen);
        Assert.Equal(1, server.UpdatesSecurity);
        Assert.Equal(1, source.UpdatesOpen(FakeJulos.Sub));                      // one machine waits, not three packages
        Assert.Equal([42.5], server.CpuSeries);

        Assert.Equal(HostProblem.NoAgent, read.Rows[1].Problem);
        Assert.False(read.Rows[1].Online);
        Assert.Equal(HostProblem.Offline, read.Rows[3].Problem);
        Assert.False(read.Rows[3].Online);
    }

    [Fact]
    public async Task Every_call_carries_the_key_and_the_person_and_nothing_secret_is_logged()
    {
        using var source = Source();
        await source.Hosts(FakeJulos.Sub);
        await source.Processes(FakeJulos.Sub, FakeJulos.Heim);
        await source.Services(FakeJulos.Sub, FakeJulos.Heim);
        Assert.NotEmpty(_julos.Requests);
        Assert.All(_julos.Requests, r => { Assert.True(r.KeyOk); Assert.Equal(FakeJulos.Sub, r.Person); });
        _julos.FailMachine(FakeJulos.Heim, 409, "agent_offline");
        _clock.Now = T0.AddMinutes(1);
        await source.Hosts(FakeJulos.Sub);
        Assert.NotEmpty(_log.Lines);
        Assert.DoesNotContain(_log.Lines, l => l.Contains(FakeJulos.Key) || l.Contains(FakeJulos.Sub) || l.Contains("hunter2") || l.Contains(_julos.Url));
    }

    [Fact]
    public async Task The_list_is_kept_for_a_few_seconds_and_then_read_again()
    {
        using var source = Source();
        await source.Hosts(FakeJulos.Sub);
        await source.Hosts(FakeJulos.Sub);
        Assert.Equal(1, _julos.Requests.Count(r => r.Method == "GET"));
        _clock.Now = T0.AddSeconds(6);
        await source.Hosts(FakeJulos.Sub);
        Assert.Equal(2, _julos.Requests.Count(r => r.Method == "GET"));
    }

    [Fact]
    public async Task The_rate_of_the_network_comes_from_two_readings()
    {
        using var source = Source();
        await source.Hosts(FakeJulos.Sub);
        Assert.Equal(0, (await source.Sample(FakeJulos.Sub, FakeJulos.Heim))!.NetIn);
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson.Replace("\"rxBytes\":1000000,\"txBytes\":500000", "\"rxBytes\":11000000,\"txBytes\":5500000"));
        _clock.Now = T0.AddSeconds(10);
        var sample = (await source.Sample(FakeJulos.Sub, FakeJulos.Heim))!;
        Assert.Equal(1.0, sample.NetIn);
        Assert.Equal(0.5, sample.NetOut);
        Assert.Equal(42.5, sample.Cpu);
        Assert.Equal(50, sample.Mem);
        Assert.Equal(55, sample.Temp);
        Assert.Null(await source.Sample(FakeJulos.Sub, FakeJulos.Spare));
    }

    [Fact]
    public async Task Performance_has_the_cores_the_disks_and_no_made_up_rate()
    {
        using var source = Source();
        var data = (await source.Performance(FakeJulos.Sub, FakeJulos.Heim))!;
        Assert.Equal(["cpu", "mem", "disk0", "disk1", "net", "temp"], data.Tiles.Select(t => t.Id));
        Assert.Equal([10, 20, 71, 70], data.Cores.Select(c => c.Percent));     // 70.5 and 69.5 rounded
        Assert.Equal("curl", data.Top[0].Name);
        Assert.All(data.Tiles.Where(t => t.Metric == Metric.Disk), t => Assert.True(t.Value < 0));      // the agent gives no disk throughput
        Assert.True(data.Tiles.Single(t => t.Id == "disk1").Warn);                                      // 93 % full
        Assert.Empty((await source.Performance(FakeJulos.Sub, FakeJulos.Old))!.Cores);                                // an agent before 0.14.0 gives no cores
        Assert.Empty((await source.Performance(FakeJulos.Sub, FakeJulos.Spare))!.Tiles);
    }

    // ---- processes -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Processes_become_a_tree_with_a_derived_origin()
    {
        using var source = Source();
        var read = await source.Processes(FakeJulos.Sub, FakeJulos.Heim);
        Assert.Equal(HostProblem.None, read.Problem);
        var byPid = read.Rows.ToDictionary(p => p.Pid);
        var order = read.Rows.Select(p => p.Pid).ToList();
        Assert.All(read.Rows.Where(p => p.ParentPid != 0), p => Assert.True(order.IndexOf(p.ParentPid) < order.IndexOf(p.Pid), "a parent comes before its child"));
        Assert.Equal(5, byPid[4120].Depth);

        var curl = byPid[4120];
        Assert.Equal(new Origin(OriginKind.User, "ada"), curl.Origin);
        Assert.Equal(ProcState.Run, curl.State);
        Assert.Equal(55.5, curl.Cpu);
        Assert.Equal(1, curl.RamMb);
        Assert.Equal(5, curl.Nice);
        Assert.Equal(2, curl.Threads);
        Assert.Equal((1700003600 - 1700000300) / 60, curl.UptimeMinutes);
        Assert.Equal("curl -u ada:hunter2 https://example.com/upload", curl.Command);

        Assert.Equal(new Origin(OriginKind.System, ""), byPid[1].Origin);
        Assert.Equal(new Origin(OriginKind.System, ""), byPid[3].Origin);                       // a kernel thread
        Assert.Equal(new Origin(OriginKind.Service, "sshd"), byPid[800].Origin);
        Assert.Equal(new Origin(OriginKind.Service, "sshd"), byPid[4100].Origin);               // the login's root half stays the service's
        Assert.Equal(new Origin(OriginKind.Container, "0123456789ab"), byPid[2210].Origin);
        Assert.Equal(new Origin(OriginKind.Service, "cron"), byPid[655].Origin);
        Assert.Equal(new Origin(OriginKind.Schedule, "cron"), byPid[9981].Origin);
        Assert.Equal(ProcState.Hang, byPid[9981].State);
        Assert.Equal(ProcState.Zombie, byPid[702].State);
        Assert.Equal("/sbin/init", byPid[1].Command);
        Assert.Equal("rsyslogd", byPid[702].Command);                                           // no command line: the name
    }

    [Fact]
    public async Task An_agent_older_than_the_path_is_too_old_whether_it_says_so_or_the_list_does()
    {
        using var source = Source();
        var old = await source.Processes(FakeJulos.Sub, FakeJulos.Old);
        Assert.Equal(HostProblem.TooOld, old.Problem);
        Assert.Empty(old.Rows);
        Assert.DoesNotContain(_julos.Requests, r => r.AgentPath == "/v1/host/processes");        // the version told it: nobody asked

        // a list that names the agent as new, answered with a 404 "unbekannt" (the path is not known)
        _julos.HostsJson = FakeJulos.DefaultHosts.Replace("\"version\":\"0.13.0\"", "\"version\":\"0.14.0\"");
        _clock.Now = T0.AddSeconds(30);
        var asked = await source.Processes(FakeJulos.Sub, FakeJulos.Old);
        Assert.Equal(HostProblem.TooOld, asked.Problem);
        Assert.Contains(_julos.Requests, r => r.AgentPath == "/v1/host/processes");
    }

    [Fact]
    public async Task Processes_of_a_machine_without_an_agent_or_off_carry_that_problem()
    {
        using var source = Source();
        Assert.Equal(HostProblem.NoAgent, (await source.Processes(FakeJulos.Sub, FakeJulos.Spare)).Problem);
        Assert.Equal(HostProblem.Offline, (await source.Processes(FakeJulos.Sub, FakeJulos.Off)).Problem);
        Assert.Empty((await source.Processes(FakeJulos.Sub, "not-a-machine")).Rows);
    }

    // ---- services and updates --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Services_map_the_two_words_of_systemd()
    {
        using var source = Source();
        var read = await source.Services(FakeJulos.Sub, FakeJulos.Heim);
        Assert.Equal(["ssh", "rsyslog", "cron", "apt-daily", "wpa"], read.Rows.Select(s => s.Name));
        Assert.Equal([ServiceState.Run, ServiceState.Fail, ServiceState.Run, ServiceState.Off, ServiceState.Start], read.Rows.Select(s => s.State));
        Assert.All(read.Rows, s => { Assert.Null(s.OnBoot); Assert.Null(s.RamMb); });
        Assert.Equal("OpenBSD Secure Shell server", read.Rows[0].Description);
    }

    [Fact]
    public async Task An_agent_that_does_not_allow_the_service_list_is_not_permitted()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/units", 403, """{"error":"not_permitted","need":"services"}""");
        using var source = Source();
        var read = await source.Services(FakeJulos.Sub, FakeJulos.Heim);
        Assert.Equal(HostProblem.NotPermitted, read.Problem);
        Assert.Empty(read.Rows);
    }

    [Fact]
    public async Task Updates_map_the_packages_the_kind_and_the_copy()
    {
        using var source = Source();
        var all = await source.Updates(FakeJulos.Sub);
        Assert.Equal(4, all.Count);
        var server = all[0];
        Assert.Equal(3, server.Open);
        Assert.Equal(1, server.Security);
        Assert.True(server.Kernel);
        Assert.Equal(CopyKind.Btrfs, server.Copy);
        Assert.Equal([PackageKind.Security, PackageKind.Kernel, PackageKind.Normal], server.Packages.Select(p => p.Kind));
        Assert.Equal("3.5.1-1", server.Packages[0].Installed);
        Assert.Equal("3.5.1-1+deb13u1", server.Packages[0].New);
        Assert.Equal(HostProblem.NoAgent, all[1].Problem);
        Assert.Equal(HostProblem.Offline, all[3].Problem);
        Assert.Equal(0, all[1].Open);
    }

    [Fact]
    public async Task An_update_check_that_fails_is_a_problem_of_that_machine_only()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/updates", 500, """{"error":"apt_failed"}""");
        using var source = Source();
        var all = await source.Updates(FakeJulos.Sub);
        Assert.Equal(HostProblem.Unreadable, all[0].Problem);
        Assert.Equal(HostProblem.None, (await source.Hosts(FakeJulos.Sub)).Rows[0].Problem);                  // the machine itself is fine
    }

    [Fact]
    public async Task The_overview_says_only_what_the_readings_show()
    {
        using var source = Source();
        var o = await source.Overview(FakeJulos.Sub);
        Assert.Equal(-1, o.LastCopyHour);                                                          // the agent knows no copies: no made-up hour
        Assert.Contains(o.Must, i => i.Kind == "diskfull" && i.Subject == "/backup" && i.N == 93);
        Assert.Contains(o.Must, i => i.Kind == "security" && i.N == 1);
        Assert.Contains(o.Risky, i => i.Kind == "down" && i.Host == "Spare");
        Assert.Contains(o.Risky, i => i.Kind == "down" && i.Host == "Sleeper");
        Assert.DoesNotContain(o.Must, i => i.Kind == "cpuhigh");
    }

    // ---- JulOS itself ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_a_connection_there_is_no_JulOS()
    {
        _link.Connected = false;
        using var source = Source();
        Assert.Equal(HostProblem.NoJulos, (await source.Hosts(FakeJulos.Sub)).Problem);
        Assert.Equal(HostProblem.NoJulos, (await source.Overview(FakeJulos.Sub)).Problem);
        Assert.Empty(_julos.Requests);
    }

    [Fact]
    public async Task Without_the_right_JulOS_refuses_and_that_is_not_permitted()
    {
        _link.Scopes = ["ai"];
        using var source = Source();
        Assert.Equal(HostProblem.NotPermitted, (await source.Hosts(FakeJulos.Sub)).Problem);
    }

    [Fact]
    public async Task Rights_the_owner_gives_after_the_connect_count_at_once_without_connecting_again()
    {
        _link.Scopes = ["ai", "signin"];             // an install from the store: linked, the strong rights still to be given
        Assert.Equal(HostProblem.NotPermitted, (await Chosen(false).Hosts(FakeJulos.Sub)).Problem);
        _julos.Granted = ["ai", "signin", HubDoor.Hosts, HubDoor.Agent];
        var read = await Chosen(false).Hosts(FakeJulos.Sub);
        Assert.Equal(HostProblem.None, read.Problem);
        Assert.Equal("Server", read.Rows[0].Name);
    }

    [Fact]
    public async Task A_wrong_key_is_not_permitted()
    {
        _link.Key = "another-key-0000";
        using var source = Source();
        Assert.Equal(HostProblem.NotPermitted, (await source.Hosts(FakeJulos.Sub)).Problem);
    }

    [Fact]
    public async Task A_person_JulOS_does_not_know_is_no_person()
    {
        using var source = Source();
        Assert.Equal(HostProblem.NoPerson, (await source.Hosts(null)).Problem);                                // a local account: no sub, no call
        Assert.Empty(_julos.Requests);
        Assert.Equal(HostProblem.NoPerson, (await source.Hosts("someone-else")).Problem);                      // JulOS answered 404 unknown_person
    }

    const string Other = "person-sub-0002";

    string SecondList(string id, string name) => $$$"""{"hosts":[{"id":"{{{id}}}","name":"{{{name}}}","hostname":"x.example.com","os":"Debian 13","agent":{"online":true,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo","updates","services"],"lastSeen":"2026-12-07T10:00:00Z"}}]}""";

    [Fact]
    public async Task Two_people_see_only_their_own_machines_and_cannot_read_another_by_its_id()
    {
        const string Mine = "00000000-0000-7000-8000-0000000000c1";
        _julos.HostsOf[Other] = SecondList(Mine, "Second");
        _julos.SetAgent(Mine, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson);
        _julos.SetAgent(Mine, "/v1/host/processes", 200, FakeJulos.ProcessesJson);
        _julos.SetAgent(Mine, "/v1/host/units", 200, FakeJulos.UnitsJson);
        _julos.SetAgent(Mine, "/v1/host/updates", 200, FakeJulos.UpdatesJson);
        using var source = Source();
        Assert.Equal(["Server", "Spare", "Old one", "Sleeper"], (await source.Hosts(FakeJulos.Sub)).Rows.Select(h => h.Name));
        Assert.Equal(["Second"], (await source.Hosts(Other)).Rows.Select(h => h.Name));
        // the id of the first person's machine, asked by the second: unknown, and JulOS is never asked for it with the second person
        Assert.Null(await source.Performance(Other, FakeJulos.Heim));
        Assert.Empty((await source.Processes(Other, FakeJulos.Heim)).Rows);
        Assert.Empty((await source.Services(Other, FakeJulos.Heim)).Rows);
        Assert.Null(await source.Sample(Other, FakeJulos.Heim));
        Assert.DoesNotContain(_julos.Requests, r => r.Person == Other && r.AgentPath is not null && r.Path.Contains(FakeJulos.Heim));
        // and the other way round
        Assert.Null(await source.Performance(FakeJulos.Sub, Mine));
        Assert.Empty((await source.Processes(FakeJulos.Sub, Mine)).Rows);
        Assert.NotNull(await source.Performance(Other, Mine));
        Assert.DoesNotContain(_julos.Requests, r => r.Person == FakeJulos.Sub && r.Path.Contains(Mine));
        Assert.Equal(1, source.UpdatesOpen(FakeJulos.Sub));                      // one machine waits, not three packages
        Assert.Equal(3, (await source.Updates(Other)).Sum(u => u.Open));
    }

    [Fact]
    public async Task A_person_without_machines_is_no_hosts()
    {
        _julos.HostsJson = """{"hosts":[]}""";
        using var source = Source();
        Assert.Equal(HostProblem.NoHosts, (await source.Hosts(FakeJulos.Sub)).Problem);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    public async Task JulOS_that_answers_with_a_fault_is_away(int status)
    {
        _julos.HostsFail = (status, "oops");
        using var source = Source();
        Assert.Equal(HostProblem.Away, (await source.Hosts(FakeJulos.Sub)).Problem);
    }

    [Fact]
    public async Task JulOS_that_cannot_be_reached_or_answers_no_JSON_is_away()
    {
        _link.BaseUrl = "http://127.0.0.1:1";
        using (var down = Source()) Assert.Equal(HostProblem.Away, (await down.Hosts(FakeJulos.Sub)).Problem);
        _link.BaseUrl = null;
        _julos.HostsJson = "this is not json";
        using var garbled = Source();
        Assert.Equal(HostProblem.NoHosts, (await garbled.Hosts(FakeJulos.Sub)).Problem);                      // no list in it: no machines
    }

    [Theory]
    [InlineData(409, "no_agent", HostProblem.NoAgent)]
    [InlineData(409, "agent_offline", HostProblem.Offline)]
    [InlineData(504, "agent_timeout", HostProblem.Unreadable)]
    [InlineData(429, "busy", HostProblem.Unreadable)]
    [InlineData(502, "agent_bad_answer", HostProblem.Unreadable)]
    public async Task The_agent_door_errors_are_the_problem_of_that_machine(int status, string code, HostProblem expected)
    {
        _julos.FailMachine(FakeJulos.Heim, status, code);
        using var source = Source();
        var read = await source.Hosts(FakeJulos.Sub);
        Assert.Equal(HostProblem.None, read.Problem);
        Assert.Equal(expected, read.Rows[0].Problem);
        Assert.False(read.Rows[0].Online);
    }

    [Fact]
    public async Task The_address_of_the_hub_is_checked_before_the_key_goes_there()
    {
        Assert.True(HubHttp.UrlOk(new("https://julos.example.com")));
        Assert.True(HubHttp.UrlOk(new("http://127.0.0.1:8080")));
        Assert.True(HubHttp.UrlOk(new("http://192.168.1.5")));
        Assert.True(HubHttp.UrlOk(new("http://julos:8080")));
        Assert.False(HubHttp.UrlOk(new("http://julos.example.com")));
        Assert.False(HubHttp.UrlOk(new("http://8.8.8.8")));
        Assert.False(HubHttp.UrlOk(new("ftp://julos.example.com")));
        Assert.False(HubHttp.UrlOk(new("https://user:pw@julos.example.com")));
        _link.BaseUrl = "http://julos.example.com";                                              // a public name over plain http: nothing is sent
        using var source = Source();
        Assert.Equal(HostProblem.Away, (await source.Hosts(FakeJulos.Sub)).Problem);
        Assert.Empty(_julos.Requests);
        await Task.CompletedTask;
    }

    // ---- the mapping alone -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_mapping_survives_wrong_shapes()
    {
        using var doc = JsonDocument.Parse("""{"processes":[{"pid":"x"},{"pid":5,"ppid":5,"name":7,"cpu":"high"},{"pid":6,"ppid":7,"name":"a"},{"pid":7,"ppid":6,"name":"b"},{"pid":6}],"units":5,"packages":null}""");
        var rows = AgentMap.Processes(doc.RootElement, T0, (_, _, _) => []);
        Assert.Equal([5], rows.Select(p => p.Pid));                                              // a loop of parents is never walked, a wrong pid is skipped
        Assert.Equal("5", rows[0].Name);
        Assert.Empty(AgentMap.Services(doc.RootElement));
        Assert.Empty(AgentMap.Updates(new("00000000-0000-7000-8000-000000000001", "x", null, null), HostState.On, null, doc.RootElement).Packages);
        Assert.Empty(AgentMap.DoorHosts(doc.RootElement));
        Assert.Empty(AgentMap.DoorHosts(JsonDocument.Parse("""{"hosts":[{"id":"../../etc","name":"x"}]}""").RootElement));          // an id that is no GUID never reaches an address
    }

    [Theory]
    [InlineData("0.14.0", true)]
    [InlineData("0.14.1", true)]
    [InlineData("1.0.0", true)]
    [InlineData("0.13.9", false)]
    [InlineData("", false)]
    [InlineData("abc", false)]
    public void The_version_of_the_agent_is_compared_as_a_version(string version, bool expected) => Assert.Equal(expected, AgentMap.VersionAtLeast(version, "0.14.0"));

    // ---- the choice ------------------------------------------------------------------------------------------------------------------------

    ChosenHosts Chosen(bool fakeAllowed) => new(_link, Source(), new FakeHosts(_clock), new FakeAllowed(fakeAllowed));

    [Fact]
    public async Task Production_without_JulOS_has_no_machines_and_says_so()
    {
        _link.Connected = false;
        var chosen = Chosen(false);
        Assert.Equal(HostProblem.NoJulos, (await chosen.Hosts(FakeJulos.Sub)).Problem);
        Assert.Equal(HostProblem.NoJulos, (await chosen.Overview(FakeJulos.Sub)).Problem);
        Assert.Equal(HostProblem.NoJulos, (await chosen.Processes(FakeJulos.Sub, "x")).Problem);
        Assert.Empty(await chosen.Updates(FakeJulos.Sub));
        Assert.Null(await chosen.Performance(FakeJulos.Sub, "x"));
        Assert.Equal(0, chosen.UpdatesOpen(FakeJulos.Sub));
    }

    [Fact]
    public async Task Development_without_JulOS_has_the_made_up_machines()
    {
        _link.Connected = false;
        var read = await Chosen(true).Hosts(FakeJulos.Sub);
        Assert.Equal(HostProblem.None, read.Problem);
        Assert.Equal(4, read.Rows.Count);
        Assert.Equal("Home server", read.Rows[0].Name);
    }

    [Fact]
    public async Task A_connection_with_both_rights_uses_JulOS_even_in_development()
    {
        var read = await Chosen(true).Hosts(FakeJulos.Sub);
        Assert.Equal("Server", read.Rows[0].Name);
    }

    [Fact]
    public async Task A_connection_without_the_rights_is_not_permitted_also_in_development()
    {
        _link.Scopes = ["ai"];
        Assert.Equal(HostProblem.NotPermitted, (await Chosen(false).Hosts(FakeJulos.Sub)).Problem);
        Assert.Equal(HostProblem.NotPermitted, (await Chosen(true).Hosts(FakeJulos.Sub)).Problem);
    }
}
