using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner.Tests;

/// <summary>Restarting a machine on a made-up JulOS: who is offered it, the question, one order, and the rows of how it ended.</summary>
public sealed class RestartPagesTests : IAsyncLifetime
{
    FakeJulos _julos = null!;
    FakeLink _link = null!;
    AppKit _kit = null!;
    string _token = "";

    const string Path = "/v1/host/restart", Health = "/v1/health", Repair = "/v1/host/restart/repair";
    const string Question = "/updates/system:" + FakeJulos.Heim + "/restart";

    static string Reading(string phase, string job = "", string extra = "") =>
        "{\"needed\":" + (phase == "idle" ? "true" : "false") + ",\"newKernel\":\"6.12.6\",\"kernelWaits\":false,\"blocked\":null,\"phase\":\"" + phase + "\",\"job\":\"" + job + "\"" + extra + "}";

    public async ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/jobs", 200, """{"jobs":[]}""");
        _link = new FakeLink(_julos) { Scopes = [HubDoor.Hosts, HubDoor.Agent, HubDoor.Updates] };
        _kit = await AppKit.StartAsync(background: false, services =>
        {
            services.AddSingleton(new FakeAllowed(false));
            services.AddSingleton<IHubLink>(_link);
            services.AddSingleton<IHubPerson>(new FakePerson());
        }, o => o with { Roles = [.. o.Roles, new AppRole("viewer", new Localized("Viewer", "Ansehen"), ["rechner.read"])] });
        _token = (await _kit.AddPersonAsync("Test Admin", "admin")).Token;
    }

    public async ValueTask DisposeAsync()
    {
        await _kit.DisposeAsync();
        await _julos.DisposeAsync();
    }

    void NewAgent(string reading)
    {
        _julos.SetAgent(FakeJulos.Heim, Path, 200, reading);          // a machine with the system service alone: nobody answers /v1/health
    }

    async Task<(HttpStatusCode Status, string Body)> Get(string url, string? token = null)
    {
        var request = _kit.Get(url, token ?? _token);
        request.Headers.Add("Accept-Language", "en");
        var response = await _kit.Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    async Task<HttpResponseMessage> Post(string url, params (string Name, string Value)[] fields)
    {
        var (_, html) = await Get("/updates");
        var found = Regex.Match(html, "name=\"" + RequestChecks.TokenField + "\" value=\"([^\"]+)\"");
        Assert.True(found.Success, "no form on the page");
        var request = _kit.Get(url, _token);
        request.Method = HttpMethod.Post;
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        request.Content = new FormUrlEncodedContent(fields.Append((RequestChecks.TokenField, found.Groups[1].Value)).Select(f => KeyValuePair.Create(f.Item1, f.Item2)));
        return await _kit.Client.SendAsync(request);
    }

    int Ordered(string path) => _julos.Orders.Count(o => o.Path == path);

    Task<List<string>> States() => _kit.ColumnAsync("select state || ' ' || coalesce(code, '-') from restarts order by started_at");

    async Task<string> Job() => (await _kit.ColumnAsync("select replace(id::text, '-', '') from restarts")).Single();

    Task Tick() => new RestartFollower(new JulosHosts(_link, TimeProvider.System, NullLogger<JulosHosts>.Instance), _kit.App.Services.GetRequiredService<NpgsqlDataSource>(), TimeProvider.System, NullLogger<RestartFollower>.Instance).TickAsync(default);

    [Fact]
    public async Task An_agent_without_the_path_has_no_row_and_nothing_to_confirm()
    {
        var (_, list) = await Get("/updates");
        Assert.DoesNotContain("Restart needed", list);
        var (status, question) = await Get(Question);
        Assert.Equal(HttpStatusCode.SeeOther, status);                        // nothing to ask: back to the list, no empty page
        Assert.DoesNotContain("name=\"confirm\"", question);
        await Post(Question, ("confirm", "1"));
        Assert.Equal(0, Ordered(Path));
        Assert.Empty(await States());
    }

    [Fact]
    public async Task A_known_permission_file_without_the_word_offers_no_restart()
    {
        NewAgent(Reading("idle"));
        Assert.Contains("id=\"go-restart:", (await Get("/updates")).Body);          // the words are not known: offered
        await Task.Delay(2100);
        _julos.SetAgent(FakeJulos.Heim, Health, 200, """{"ok":true,"allow":["updates"]}""");
        Assert.DoesNotContain("id=\"go-restart:", (await Get("/updates")).Body);
    }

    [Fact]
    public async Task An_order_the_permission_file_refuses_says_so_and_is_not_offered_again()
    {
        NewAgent(Reading("idle"));
        _julos.SetOrder(FakeJulos.Heim, Path, 403, """{"error":"not_permitted","need":"reboot"}""");
        await Post(Question, ("confirm", "1"));
        Assert.Equal(["failed not_permitted"], await States());
        var (_, list) = await Get("/updates");
        Assert.Contains("Not allowed", list);
        Assert.DoesNotContain("href=\"" + Question + "\"", list);
    }

    [Fact]
    public async Task A_waiting_kernel_brings_all_waiting_packages_and_the_question_says_how_many()
    {
        NewAgent(Reading("idle").Replace("\"kernelWaits\":false", "\"kernelWaits\":true", StringComparison.Ordinal));
        var (_, question) = await Get(Question);
        Assert.Contains("Installs 3 updates first, the new system kernel among them.", question);
        Assert.Contains("Everything on it is away for about 3 minutes.", question);
    }

    [Fact]
    public async Task The_row_leads_to_the_question_and_twice_orders_once()
    {
        NewAgent(Reading("idle"));
        var (_, list) = await Get("/updates");
        Assert.Contains("Restart needed", list);
        Assert.Contains("the new system kernel works only after it", list);
        Assert.Contains("href=\"" + Question + "\"", list);
        Assert.Contains("id=\"go-restart:", list);
        var (_, question) = await Get(Question);
        Assert.Contains("Restart Server?", question);
        Assert.Contains("Everything on it is away for about 3 minutes.", question);
        Assert.DoesNotContain("packages first", question);          // the kernel is in already: nothing is installed
        Assert.Contains("<title>Restart Server?", question);
        var first = await Post(Question, ("confirm", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, first.StatusCode);
        var second = await Post(Question, ("confirm", "1"));
        Assert.Equal("/updates", second.Headers.Location!.OriginalString);
        Assert.Equal(1, Ordered(Path));
        Assert.Equal(["running -"], await States());
        var (_, running) = await Get("/updates");
        Assert.Contains("Restarting", running);
        Assert.DoesNotContain("Restart needed", running);
    }

    [Fact]
    public async Task The_restart_key_keeps_its_words_on_a_phone_in_every_state()
    {
        NewAgent(Reading("idle"));
        static string Key(string html) => Regex.Match(html, "<b-jobkey[^>]* id=\"go-restart:" + FakeJulos.Heim + "\"").Value;
        var need = (await Get("/updates")).Body;
        Assert.Contains("class=\"jk\"", Key(need));
        Assert.DoesNotContain("jk-round", Key(need));
        await Post(Question, ("confirm", "1"));
        Assert.DoesNotContain("jk-round", Key((await Get("/updates")).Body));
        NewAgent(Reading("done", await Job()));
        await Tick();
        await Task.Delay(JulosHosts.SnapshotKeep + TimeSpan.FromMilliseconds(200));      // what the machine said last is kept that long
        var done = (await Get("/updates")).Body;
        Assert.DoesNotContain("jk-round", Key(done));
        Assert.Contains("is-ok is-own", done);
    }

    [Fact]
    public async Task While_the_restart_runs_and_the_machines_cannot_be_read_the_parts_give_no_answer()
    {
        NewAgent(Reading("idle"));
        await Post(Question, ("confirm", "1"));
        const string key = "id=\"go-restart:" + FakeJulos.Heim + "\" data-state=\"running\"";
        Assert.Contains(key, (await Get("/updates")).Body);
        _julos.HostsFail = (502, "away");
        await Task.Delay(JulosHosts.SnapshotKeep + TimeSpan.FromMilliseconds(200));      // the list of machines is kept that long
        // the script keeps the row and its keys, and asks again
        Assert.NotEqual(HttpStatusCode.OK, (await Get("/updates/live")).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await Get("/updates/keys")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Get("/updates")).Status);
        _julos.HostsFail = null;
        await Task.Delay(JulosHosts.SnapshotKeep + TimeSpan.FromMilliseconds(200));
        Assert.Contains(key, (await Get("/updates/live")).Body);
    }

    [Fact]
    public async Task A_machine_of_somebody_else_is_unknown()
    {
        NewAgent(Reading("idle"));
        const string foreign = "00000000-0000-7000-8000-0000000000ff";
        var restart = await Post("/updates/system:" + foreign + "/restart", ("confirm", "1"));
        Assert.Equal(HttpStatusCode.NotFound, restart.StatusCode);
        var fix = await Post("/updates", ("fix", foreign));
        Assert.Equal(HttpStatusCode.NotFound, fix.StatusCode);
        Assert.Empty(_julos.Orders);
        Assert.Empty(await States());
    }

    [Fact]
    public async Task Who_may_only_look_is_offered_nothing()
    {
        NewAgent(Reading("idle"));
        var viewer = (await _kit.AddPersonAsync("Test Viewer", "viewer")).Token;
        var (_, list) = await Get("/updates", viewer);
        Assert.DoesNotContain("Restart needed", list);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Question, viewer)).Status);
    }

    [Fact]
    public async Task When_it_is_back_the_row_says_so()
    {
        NewAgent(Reading("idle"));
        await Post(Question, ("confirm", "1"));
        NewAgent(Reading("done", await Job()));
        await Tick();
        Assert.Equal(["done ok"], await States());
        var (_, list) = await Get("/updates");
        Assert.Contains("Server is back", list);
        Assert.Contains("All apps are running", list);
    }

    [Fact]
    public async Task What_stays_away_is_named_and_can_be_run_again()
    {
        NewAgent(Reading("idle"));
        await Post(Question, ("confirm", "1"));
        NewAgent(Reading("partial", await Job(), ",\"missing\":[{\"name\":\"<b>Caddy\",\"code\":\"stops\"}]"));
        _julos.SetAgent(FakeJulos.Heim, Repair, 200, """{"phase":"returning"}""");
        await Tick();
        Assert.Equal(["partial partial"], await States());
        var (_, list) = await Get("/updates");
        Assert.Contains("&lt;b&gt;Caddy does not start", list);
        Assert.Contains("Apps are away", list);
        Assert.Contains("name=\"fix\"", list);
        Assert.Contains("is-fail is-own", list);
        Assert.DoesNotContain("<b>Caddy", list);
        await Post("/updates", ("fix", FakeJulos.Heim));
        Assert.Equal(1, Ordered(Repair));
        Assert.Equal(["running repair"], await States());
    }

    [Theory]
    [InlineData("busy", "Busy right now")]
    [InlineData("docker_unavailable", "Docker hangs")]
    [InlineData("too_many", "Too many containers")]
    public async Task A_refused_order_ends_the_run_and_the_row_says_why(string code, string words)
    {
        NewAgent(Reading("idle"));
        _julos.SetOrder(FakeJulos.Heim, Path, 409, "{\"error\":\"" + code + "\"}");
        var answer = await Post(Question, ("confirm", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, answer.StatusCode);
        Assert.Equal(["failed " + code], await States());
        var (_, list) = await Get("/updates");
        Assert.Contains("Not restarted", list);
        Assert.Contains(words, list);
        Assert.Contains("href=\"" + Question + "\"", list);
        Assert.Contains("id=\"go-restart:", list);
    }

    [Fact]
    public async Task A_failed_upgrade_that_left_a_container_down_can_be_fixed()
    {
        NewAgent(Reading("idle"));
        await Post(Question, ("confirm", "1"));
        NewAgent(Reading("failed", await Job(), ",\"code\":\"apt_locked\",\"missing\":[{\"name\":\"Caddy\",\"code\":\"start_failed\"}]"));
        _julos.SetOrder(FakeJulos.Heim, Repair, 200, """{"phase":"returning"}""");
        await Tick();
        Assert.Equal(["partial apt_locked"], await States());
        var (_, list) = await Get("/updates");
        Assert.Contains("Caddy does not start", list);
        await Post("/updates", ("fix", FakeJulos.Heim));
        Assert.Equal(1, Ordered(Repair));
        Assert.Equal(["running repair"], await States());
    }

    [Fact]
    public async Task Without_the_right_to_start_containers_fix_orders_nothing()
    {
        NewAgent(Reading("idle"));
        await Post(Question, ("confirm", "1"));
        NewAgent(Reading("partial", await Job(), ",\"missing\":[{\"name\":\"Caddy\",\"code\":\"not_permitted\"}]"));
        await Tick();
        await Post("/updates", ("fix", FakeJulos.Heim));
        Assert.Equal(0, Ordered(Repair));
        Assert.Equal(["partial partial"], await States());
    }

    [Theory]
    [InlineData(409, "not_partial")]
    [InlineData(0, "agent_timeout")]
    public async Task A_repair_without_a_word_of_an_end_is_read_from_the_state(int status, string code)
    {
        NewAgent(Reading("idle"));
        await Post(Question, ("confirm", "1"));
        var job = await Job();
        NewAgent(Reading("partial", job, ",\"missing\":[{\"name\":\"Caddy\",\"code\":\"stops\"}]"));
        await Tick();
        if (status == 0) _julos.FailPath(FakeJulos.Heim, Repair, 504, code);
        else _julos.SetOrder(FakeJulos.Heim, Repair, status, "{\"error\":\"" + code + "\"}");
        await Post("/updates", ("fix", FakeJulos.Heim));
        Assert.Equal(["running repair"], await States());
        NewAgent(Reading("done", job));
        await Tick();
        Assert.Equal(["done repaired"], await States());
    }

    [Fact]
    public async Task Containers_that_were_not_checked_are_not_said_to_run()
    {
        NewAgent(Reading("idle"));
        await Post(Question, ("confirm", "1"));
        NewAgent(Reading("done", await Job(), ",\"code\":\"not_checked\""));
        await Tick();
        var (_, list) = await Get("/updates");
        Assert.Contains("Server is back", list);
        Assert.Contains("Containers not checked", list);
        Assert.DoesNotContain("All apps are running", list);
    }

    // the real case: a meta package and the new kernel it brings, both security and both held back by `upgrade`
    const string RealCase = """{"manager":"apt","count":2,"security":2,"proxmox":false,"keptBack":["linux-image-amd64"],"packages":[{"name":"linux-image-amd64","from":"6.12.5-1","to":"6.12.119-1","security":true,"new":false},{"name":"linux-image-6.12.119-amd64","from":"","to":"6.12.119-1","security":true,"new":true}]}""";
    const string NoneWaiting = """{"manager":"apt","count":0,"security":0,"proxmox":false,"packages":[]}""";
    const string Kernel = """{"needed":false,"newKernel":null,"kernelWaits":true,"blocked":null,"phase":"idle","job":""}""";
    const string MachineRestart = "/machines/" + FakeJulos.Heim + "/restart";

    void RealMachine()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/updates", 200, RealCase);
        NewAgent(Kernel);
    }

    [Fact]
    public async Task A_waiting_kernel_is_one_entry_with_one_key_on_both_pages()
    {
        RealMachine();
        var (_, first) = await Get("/");
        Assert.Contains("New system kernel", first);
        Assert.Contains("goes in with the restart", first);
        Assert.DoesNotContain("security update", first);
        var (_, list) = await Get("/updates");
        Assert.Contains("New system kernel", list);
        Assert.Contains("goes in with the restart", list);
        Assert.DoesNotContain("id=\"go-system:" + FakeJulos.Heim + "\"", list);       // the row of the two packages stays hidden
        var (_, question) = await Get(MachineRestart);
        Assert.Contains("Installs the new system kernel first (2 packages).", question);
        Assert.Contains("Everything on it is away for about 3 minutes.", question);
    }

    [Fact]
    public async Task The_restart_of_the_machine_puts_the_kernel_in_and_never_reboots_plain()
    {
        RealMachine();
        Assert.Equal(HttpStatusCode.SeeOther, (await Post(MachineRestart, ("confirm", "1"))).StatusCode);
        var order = Assert.Single(_julos.Orders);
        Assert.Equal(Path, order.Path);
        Assert.True(order.Body.GetProperty("kernel").GetBoolean());
        Assert.Equal(0, Ordered("/v1/host/reboot"));
        Assert.Equal(["running -"], await States());

        // back again: the packages are read anew, and neither page shows the need
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/updates", 200, RealCase);
        await Get("/");
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/updates", 200, NoneWaiting);
        NewAgent(Reading("done", await Job()));
        await Task.Delay(2100);                                          // what the machine said about its restart is kept that long
        await new RestartFollower(_kit.App.Services.GetRequiredService<IHostSource>(), _kit.App.Services.GetRequiredService<NpgsqlDataSource>(), TimeProvider.System, NullLogger<RestartFollower>.Instance).TickAsync(default);
        Assert.Equal(["done ok"], await States());
        await Task.Delay(JulosHosts.SnapshotKeep + TimeSpan.FromMilliseconds(200));
        Assert.DoesNotContain("New system kernel", (await Get("/")).Body);
        var (_, list) = await Get("/updates");
        Assert.DoesNotContain("New system kernel", list);
        Assert.DoesNotContain("security update", list);
    }

    [Fact]
    public async Task A_Proxmox_host_that_needs_a_restart_has_the_plain_one_on_both_pages()
    {
        // a real host says its system is Debian: only the agent says that it is Proxmox
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson.Replace("\"rebootRequired\":false", "\"rebootRequired\":true,\"proxmox\":true", StringComparison.Ordinal));
        NewAgent(Reading("idle").Replace("\"blocked\":null", "\"blocked\":\"proxmox\"", StringComparison.Ordinal));
        var (_, first) = await Get("/?all=1");
        Assert.Contains("Restart needed", first);
        Assert.Contains("href=\"" + MachineRestart + "\"", first);
        var (_, list) = await Get("/updates");
        Assert.Contains("Restart needed", list);
        Assert.Contains("href=\"" + MachineRestart + "?from=updates\"", list);
        Assert.Contains("go off with it", (await Get(MachineRestart)).Body);
        await Post(MachineRestart, ("confirm", "1"));
        Assert.Equal(["/v1/host/reboot"], _julos.Orders.Select(o => o.Path));
    }

    [Fact]
    public async Task A_container_is_neither_restarted_nor_shut_down_whoever_asks()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson.Replace("\"rebootRequired\":false", "\"rebootRequired\":true,\"virt\":{\"kind\":\"container\"}", StringComparison.Ordinal));
        NewAgent(Reading("idle"));
        var (_, first) = await Get("/?all=1");
        // the other made-up agent tells the same start, kernel, processors and memory: it is the carrier
        Assert.Contains("runs on Old one", first);
        Assert.DoesNotContain("href=\"" + MachineRestart + "\"", first);
        foreach (var url in new[] { MachineRestart, "/machines/" + FakeJulos.Heim + "/shutdown" })
        {
            var (_, page) = await Get(url);
            Assert.Contains("This is a container.", page);
            Assert.DoesNotContain("name=\"confirm\"", page);
            var answer = await Post(url, ("confirm", "1"));
            Assert.NotEqual(HttpStatusCode.SeeOther, answer.StatusCode);
            Assert.Contains("This is a container.", await answer.Content.ReadAsStringAsync());
        }
        await Post(Question, ("confirm", "1"));
        Assert.Empty(_julos.Orders);
    }
}
