using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Rechner.Hosts;

namespace Rechner.Tests;

/// <summary>The live numbers of the pages of the machines: the parts answer the pages' markup and refuse what the pages would, the ticker names a page only while it is watched, and the processes keep their places.</summary>
public sealed class LiveNumbersTests : IAsyncLifetime
{
    FakeJulos _julos = null!;
    FakePerson _person = null!;
    readonly Clock _clock = new();
    AppKit _kit = null!;
    Guid _id;
    string _token = "";

    public async ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _person = new FakePerson();
        _kit = await AppKit.StartAsync(background: false, services =>
        {
            services.AddSingleton(new FakeAllowed(false));
            services.AddSingleton<IHubLink>(new FakeLink(_julos));
            services.AddSingleton<IHubPerson>(_person);
            services.AddSingleton(sp => new HostsTicker(sp.GetRequiredService<LiveHub>(), _clock));
        }, o => o with { Roles = [.. o.Roles, new AppRole("starter", new Localized("Starter", "Starter"), [RechnerPermissions.Update])] });
        (_id, _token) = await _kit.AddPersonAsync("Test Admin", "admin");
    }

    public async ValueTask DisposeAsync()
    {
        await _kit.DisposeAsync();
        await _julos.DisposeAsync();
    }

    async Task<HttpResponseMessage> Get(string url, string token, bool part = false)
    {
        var request = _kit.Get(url, token);
        request.Headers.Add("Accept-Language", "en");
        if (part) request.Headers.Add("X-Base-Part", "1");
        return await _kit.Client.SendAsync(request);
    }

    async Task<string> Text(string url, bool part = false)
    {
        var response = await Get(url, _token, part);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    // the region of a page: what it asks again, and what stands in it
    static (string Name, string Address, string Inner) Region(string html)
    {
        var found = Regex.Match(html, "<b-region[^>]*data-region=\"([^\"]+)\"[^>]*data-src=\"([^\"]+)\"[^>]*>(.*?)</b-region>", RegexOptions.Singleline);
        Assert.True(found.Success, "no live region on the page");
        return (found.Groups[1].Value, WebUtility.HtmlDecode(found.Groups[2].Value), found.Groups[3].Value);
    }

    [Theory]
    [InlineData("/", "overview", "/overview/live")]
    [InlineData("/performance?host=" + FakeJulos.Heim + "&tile=mem", "performance", "/performance/live?")]
    [InlineData("/performance?host=" + FakeJulos.Heim + "&range=24h", "performance", "/performance/live?")]
    [InlineData("/processes?host=" + FakeJulos.Heim + "&sort=name&dir=asc", "processes", "/processes/live?")]
    [InlineData("/processes?host=" + FakeJulos.Heim + "&view=tree&f=system&q=s", "processes", "/processes/live?")]
    [InlineData("/services?host=" + FakeJulos.Heim + "&f=failed&q=sys", "services", "/services/live?")]
    public async Task The_part_answers_the_markup_of_the_pages_region(string url, string name, string address)
    {
        var region = Region(await Text(url));
        Assert.Equal(name, region.Name);
        Assert.StartsWith(address, region.Address);

        var response = await Get(region.Address, _token, part: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(region.Inner.Trim(), (await response.Content.ReadAsStringAsync()).Trim());
        Assert.InRange(int.Parse(Regex.Match(response.Headers.GetValues("X-Base-Counts").Single(), @"calls=(\d+)").Groups[1].Value), 1, 3);
    }

    [Fact]
    public async Task A_machine_that_is_not_the_persons_is_refused_by_the_parts()
    {
        const string Mine = "00000000-0000-7000-8000-0000000000c1";
        _julos.HostsOf["person-sub-0002"] = $$$"""{"hosts":[{"id":"{{{Mine}}}","name":"Second box","hostname":"x.example.com","os":"Debian 13","agent":{"online":true,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo","updates","services"],"lastSeen":"2026-12-07T10:00:00Z"}}]}""";
        _julos.SetAgent(Mine, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson);
        var second = await _kit.AddPersonAsync("Second Person", "admin");
        _person.ByUser[second.Id] = "person-sub-0002";

        foreach (var url in new[] { "/performance/live", "/processes/live", "/services/live" })
        {
            var response = await Get(url + "?host=" + FakeJulos.Heim, second.Token, part: true);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.DoesNotContain(_julos.Requests, r => r.Person == "person-sub-0002" && r.Path.Contains(FakeJulos.Heim));
    }

    [Fact]
    public async Task A_part_needs_the_permission_to_read()
    {
        var starter = await _kit.AddPersonAsync("Test Starter", "starter");
        foreach (var url in new[] { "/overview/live", "/performance/live", "/processes/live", "/services/live" })
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(url, starter.Token, part: true)).StatusCode);
    }

    [Fact]
    public async Task A_page_and_its_part_say_that_somebody_watches()
    {
        var ticker = _kit.App.Services.GetRequiredService<HostsTicker>();
        Assert.False(ticker.Watching(_id, HostsTicker.Services));
        await Text("/services/live?host=" + FakeJulos.Heim, part: true);
        Assert.True(ticker.Watching(_id, HostsTicker.Services));
        Assert.False(ticker.Watching(_id, HostsTicker.Processes));
    }

    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void The_ticker_names_a_page_in_its_period_and_only_while_it_is_watched()
    {
        var clock = new Clock();
        var hub = new LiveHub();
        var ticker = new HostsTicker(hub, clock);
        var person = Guid.NewGuid();
        using var stream = hub.Subscribe(HostsTicker.Topic(person));
        List<string> Rounds(int n)
        {
            for (var i = 0; i < n; i++) { clock.Now += HostsTicker.Step; ticker.Tick(); }
            var named = new List<string>();
            while (stream.Reader.TryRead(out var e)) { Assert.Equal("region", e.Name); named.Add(e.Data); }
            return named;
        }

        Assert.Empty(Rounds(6));                                   // nobody watches
        foreach (var page in new[] { HostsTicker.Performance, HostsTicker.Processes, HostsTicker.Overview, HostsTicker.Services }) ticker.Watch(person, page);
        var first = Rounds(2);                                     // 10 s after the last look
        Assert.Equal(2, first.Count(p => p == HostsTicker.Performance));
        Assert.Equal(2, first.Count(p => p == HostsTicker.Processes));
        Assert.Single(first, HostsTicker.Overview);
        var later = Rounds(30);
        Assert.DoesNotContain(HostsTicker.Performance, later);      // three periods passed without a look
        Assert.DoesNotContain(HostsTicker.Processes, later);
        Assert.Equal(2, later.Count(p => p == HostsTicker.Services));       // 30 s apart, for 90 s
        Assert.Empty(Rounds(6));
    }

    static ProcessInfo Row(int pid, string name, double cpu) => new(pid, 0, 0, name, "root", ProcState.Run, new Origin(OriginKind.System, ""), cpu, 1, 0, 0, 1, null, 0, 0, "", []);

    static string Names(IReadOnlyList<ProcessInfo> rows) => string.Join(',', rows.Select(r => r.Name));

    [Fact]
    public void A_view_keeps_its_places_and_belongs_to_one_person()
    {
        var clock = new Clock();
        var orders = new ProcessOrders(clock);
        var me = Guid.NewGuid();
        var token = ProcessOrders.NewToken();

        Assert.Equal("a,b,c", Names(orders.Keep(token, me, [Row(1, "a", 3), Row(2, "b", 2), Row(3, "c", 1)])));
        // c is now first by load and b has ended: the places stay, the new one stands at the end
        IReadOnlyList<ProcessInfo> next = [Row(3, "c", 9), Row(4, "d", 5), Row(1, "a", 1)];
        Assert.Equal("a,c,d", Names(orders.Keep(token, me, next)));
        // another person's token, an unknown one and a malformed one give the usual order
        Assert.Equal("c,d,a", Names(orders.Keep(token, Guid.NewGuid(), next)));
        Assert.Equal("c,d,a", Names(orders.Keep(ProcessOrders.NewToken(), me, next)));
        Assert.Equal("c,d,a", Names(orders.Keep("nonsense", me, next)));
        Assert.Equal("a,c,d", Names(orders.Keep(token, me, next)));

        clock.Now += ProcessOrders.Unused + TimeSpan.FromSeconds(1);
        Assert.Equal("c,d,a", Names(orders.Keep(token, me, next)));      // forgotten
        Assert.Equal(1, orders.Count);
        for (var i = 0; i < ProcessOrders.Views + 5; i++) orders.Keep(ProcessOrders.NewToken(), me, next);
        Assert.Equal(ProcessOrders.Views, orders.Count);
    }

    const string Old = "00000000-0000-7000-8000-0000000000b4", Problem = "JulOS does not answer", Off = "The agent is not connected";

    static Task Cached() => Task.Delay(JulosHosts.SnapshotKeep + TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

    List<string> Reads() => [.. _julos.Requests.Select(r => r.AgentPath is null ? r.Path : r.Path.Split('/')[^2] + " " + r.AgentPath).Order()];

    [Theory]
    [InlineData("/performance/live", "/v1/host/processes")]
    [InlineData("/processes/live", "/v1/host/processes")]
    [InlineData("/services/live", "/v1/host/units")]
    public async Task A_part_of_one_machine_asks_that_machines_agent_only(string url, string path)
    {
        await Text(url + "?host=" + FakeJulos.Heim, part: true);
        Assert.Equal(new[] { "/api/hosts/v1", FakeJulos.Heim + " /v1/host/sysinfo", FakeJulos.Heim + " " + path }.Order(), Reads());
    }

    [Fact]
    public async Task The_sampler_reads_only_the_watched_machine_every_round()
    {
        var sampler = _kit.App.Services.GetRequiredService<Sampler>();
        var at = new DateTimeOffset(2026, 3, 10, 12, 0, 5, TimeSpan.Zero);
        _kit.App.Services.GetRequiredService<ViewTracker>().Touch(FakeJulos.Heim);
        await sampler.TickAsync(at, default);
        await sampler.TickAsync(at.AddSeconds(5), default);
        Assert.Equal(2, sampler.LiveMinute(FakeJulos.Heim).Count);
        Assert.Single(sampler.LiveMinute(Old));
        Assert.Single(_julos.Requests, r => r.Path.Contains(Old) && r.AgentPath == "/v1/host/sysinfo");
        Assert.Equal(2, await sampler.TickAsync(at.AddSeconds(60), default));      // still one row per machine and minute
    }

    [Theory]
    [InlineData("/performance", "/performance/live")]
    [InlineData("/processes", "/processes/live")]
    [InlineData("/services", "/services/live")]
    public async Task A_machine_that_is_off_is_shown_as_off_and_comes_back(string url, string address)
    {
        var online = _julos.HostsJson;
        var off = new Regex("\"online\":true").Replace(online, "\"online\":false", 1);       // the first machine
        _julos.HostsJson = off;
        var region = Region(await Text(url + "?host=" + FakeJulos.Heim));             // opened while it is off
        Assert.StartsWith(address, region.Address);
        Assert.Contains(Off, region.Inner);
        Assert.DoesNotContain("mb-live", region.Inner);
        Assert.Equal(region.Inner.Trim(), (await Text(region.Address, part: true)).Trim());

        _julos.HostsJson = online;
        await Cached();
        var back = await Text(region.Address, part: true);
        Assert.DoesNotContain(Off, back);
        Assert.Contains("mb-live", back);

        _julos.HostsJson = off;
        await Cached();
        var gone = await Text(region.Address, part: true);
        Assert.Contains(Off, gone);
        Assert.DoesNotContain("mb-live", gone);
    }

    [Theory]
    [InlineData("/overview/live")]
    [InlineData("/performance/live?host=" + FakeJulos.Heim)]
    [InlineData("/processes/live?host=" + FakeJulos.Heim)]
    [InlineData("/services/live?host=" + FakeJulos.Heim)]
    public async Task A_short_failure_keeps_the_numbers_and_a_long_one_shows_the_problem(string address)
    {
        _julos.HostsFail = (503, "");
        Assert.Equal(HttpStatusCode.NotFound, (await Get(address, _token, part: true)).StatusCode);
        _clock.Now += HostsTicker.Patience - TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.NotFound, (await Get(address, _token, part: true)).StatusCode);
        _clock.Now += TimeSpan.FromSeconds(1);
        var failed = await Text(address, part: true);
        Assert.Contains(Problem, failed);
        Assert.DoesNotContain("mb-live", failed);

        _julos.HostsFail = null;
        await Cached();
        Assert.DoesNotContain(Problem, await Text(address, part: true));
        _julos.HostsFail = (503, "");                                                // a new failure counts from the start
        await Cached();
        Assert.Equal(HttpStatusCode.NotFound, (await Get(address, _token, part: true)).StatusCode);
    }

    [Fact]
    public void An_ended_process_keeps_its_place_until_a_new_one_takes_it()
    {
        var clock = new Clock();
        var orders = new ProcessOrders(clock);
        var me = Guid.NewGuid();
        var token = ProcessOrders.NewToken();
        static string Said(IReadOnlyList<ProcessInfo> rows) => string.Join(',', rows.Select(r => r.State == ProcState.Ended ? "-" + r.Name : r.Name));
        string Look(IReadOnlyList<ProcessInfo> shown, IReadOnlyList<ProcessInfo>? living = null) => Said(orders.Keep(token, me, shown, living ?? shown));
        ProcessInfo a = Row(1, "a", 3), b = Row(2, "b", 2), c = Row(3, "c", 1), d = Row(4, "d", 9), e = Row(5, "e", 8);

        Assert.Equal("a,b,c", Look([a, b, c]));
        Assert.Equal("a,-b,c,d", Look([d, a, c]));                  // b ended just now: the new one goes to the end
        clock.Now += ProcessOrders.Shown;
        Assert.Equal("a,e,c,d", Look([e, d, a, c]));                // shown for a round: the next new one takes the place
        Assert.Equal("-a,e,c,d", Look([e, d, c]));
        Assert.Equal("-a,e,c,d,b", Look([e, d, c, b]));            // not yet a round: the end again
        Assert.Equal("-a,e,c,d,b", Look([e, d, b], [e, d, b, c]));        // c only left the filter: it stays as it is
        clock.Now += ProcessOrders.Shown;
        Assert.Equal("a,e,c,d,b", Look([a, e, c, d, b]));
    }

    [Fact]
    public async Task The_rows_of_an_open_processes_page_do_not_jump()
    {
        static string Agent(params (int Pid, string Name, double Cpu)[] rows) => "{\"processes\":[" + string.Join(',', rows.Select(r =>
            $$$"""{"pid":{{{r.Pid}}},"ppid":0,"name":"{{{r.Name}}}","user":"root","state":"S","cpu":{{{r.Cpu.ToString(System.Globalization.CultureInfo.InvariantCulture)}}},"rss":1048576,"threads":1,"start":1700000000,"nice":0,"cmd":""}""")) + "],\"count\":" + rows.Length + ",\"truncated\":false,\"windowMs\":400}";
        static List<string> Listed(string html) => Regex.Matches(html, ">(proc-[a-z]+)<").Select(m => m.Groups[1].Value).ToList();
        // the whole row of one process, and the number on the chip of all processes
        static string Line(string html, string name) => Regex.Matches(html, "<tr[^>]*class=\"t-row[^>]*>.*?</tr>", RegexOptions.Singleline).Select(m => m.Value).Single(r => r.Contains(">" + name + "<"));

        _julos.SetAgent(FakeJulos.Heim, "/v1/host/processes", 200, Agent((11, "proc-a", 30), (12, "proc-b", 20), (13, "proc-c", 10)));
        var page = await Text("/processes?host=" + FakeJulos.Heim);
        Assert.Equal(["proc-a", "proc-b", "proc-c"], Listed(page));
        var address = Region(page).Address;

        _julos.SetAgent(FakeJulos.Heim, "/v1/host/processes", 200, Agent((13, "proc-c", 90), (14, "proc-d", 50), (11, "proc-a", 5)));
        await Task.Delay(JulosHosts.ProcessKeep + TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        // b has ended: its row stays where it was, dimmed and without anything to do; the new one goes to the end
        var next = await Text(address, part: true);
        Assert.Equal(["proc-a", "proc-b", "proc-c", "proc-d"], Listed(next));
        var ended = Line(next, "proc-b");
        Assert.Contains("t-row off", ended);
        Assert.Contains("Ended", ended);
        Assert.DoesNotContain("checkbox", ended);
        Assert.DoesNotContain("/soon/", ended);
        Assert.DoesNotContain("<a href=", ended);
        Assert.Contains("checkbox", Line(next, "proc-a"));
        Assert.DoesNotContain("value=\"12\"", next);
        Assert.Matches("3 of 3", next);                                                                             // only the living are counted

        // the next new one takes the ended place; nothing else moves
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/processes", 200, Agent((13, "proc-c", 90), (14, "proc-d", 50), (11, "proc-a", 5), (15, "proc-e", 1)));
        await Task.Delay(JulosHosts.ProcessKeep + TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        Assert.Equal(["proc-a", "proc-e", "proc-c", "proc-d"], Listed(await Text(address, part: true)));
        Assert.Equal(["proc-c", "proc-d", "proc-a", "proc-e"], Listed(await Text("/processes?host=" + FakeJulos.Heim)));     // a new look sorts anew
    }
}
