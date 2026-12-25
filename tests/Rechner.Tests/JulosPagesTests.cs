using System.Net;
using System.Text.RegularExpressions;
using Rechner.Hosts;
using Microsoft.Extensions.DependencyInjection;

namespace Rechner.Tests;

/// <summary>
/// The pages of the app on a made-up JulOS (<see cref="FakeJulos"/>), the way production runs without the made-up machines (<see cref="FakeAllowed"/> false): the real data of the doors on every page, and on every page the words of each state in which
/// there is nothing to show. The texts are those of <c>Texts/en.txt</c>; the person's language is the default (English).
/// </summary>
public sealed class JulosPagesTests : IAsyncLifetime
{
    static readonly string[] Pages = ["/", "/performance", "/processes", "/services", "/updates"];

    FakeJulos _julos = null!;
    FakeLink _link = null!;
    FakePerson _person = null!;
    AppKit _kit = null!;
    string _token = "";

    public async ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _link = new FakeLink(_julos);
        _person = new FakePerson();
        _kit = await AppKit.StartAsync(background: false, services =>
        {
            services.AddSingleton(new FakeAllowed(false));
            services.AddSingleton<IHubLink>(_link);
            services.AddSingleton<IHubPerson>(_person);
        });
        _token = (await _kit.AddPersonAsync("Test Admin", "admin")).Token;
    }

    public async ValueTask DisposeAsync()
    {
        await _kit.DisposeAsync();
        await _julos.DisposeAsync();
    }

    async Task<string> Page(string url)
    {
        var request = _kit.Get(url, _token);
        request.Headers.Add("Accept-Language", "en");
        var response = await _kit.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task A_failed_service_is_on_the_first_page_without_a_look_at_the_services_and_a_machine_that_cannot_say_them_is_quiet()
    {
        _julos.SetAgent(FakeJulos.Old, "/v1/host/units", 403, """{"error":"not_permitted","need":"services"}""");
        Assert.DoesNotContain("rsyslog", await Page("/"));
        await _kit.App.Services.GetRequiredService<Sampler>().TickAsync(DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var html = await Page("/");
        Assert.Contains("Service rsyslog has failed", html);
        Assert.Contains(_julos.Requests, r => r.AgentPath == "/v1/host/units");
        Assert.Single(Regex.Matches(html, "Service [a-z0-9.-]+ has failed"));
    }

    [Fact]
    public async Task A_machine_with_Docker_and_guests_is_asked_about_with_both_sentences()
    {
        _julos.HostsJson = FakeJulos.DefaultHosts.Replace("[\"host\",\"sysinfo\",\"updates\",\"services\"]", "[\"host\",\"sysinfo\",\"updates\",\"services\",\"docker\"]");
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/updates", 200, FakeJulos.UpdatesJson.Replace("\"manager\":\"apt\"", "\"manager\":\"apt\",\"proxmox\":true"));
        var html = await Page("/machines/" + FakeJulos.Heim + "/restart");
        Assert.True(html.Contains("go off with it"), html.Split("<main")[^1]);
        Assert.Contains("If JulOS runs on this machine, JulOS is away", html);
    }

    // what the machine says about itself, and what runs on it: only a machine that says "no" to both, with a whole process list without containers or guests, is shut down
    [Theory]
    [InlineData(null, false, "bash", false, "It is not known what runs here.")]                // an agent that does not say whether it is Proxmox
    [InlineData("null", false, "bash", true, "It is not known what runs here.")]               // a list that was cut
    [InlineData("null", false, "containerd-shim", false, "Docker and maybe JulOS run here.")]  // containers without the system's Docker
    [InlineData("null", false, "kvm", false, "Other machines run here.")]
    [InlineData("null", true, "bash", false, "Docker and maybe JulOS run here.")]
    [InlineData("{\"product\":\"ve\",\"version\":\"8.4\"}", false, "bash", false, "Other machines run here.")]
    [InlineData("null", false, "bash", false, null)]
    [InlineData("null", false, "kvm-irqfd-clean", false, null)]                                // a thread of the kernel, no guest
    public async Task A_shutdown_goes_only_to_a_machine_that_is_known_to_carry_nothing(string? proxmox, bool docker, string program, bool cut, string? why)
    {
        if (docker) _julos.HostsJson = FakeJulos.DefaultHosts.Replace("[\"host\",\"sysinfo\",\"updates\",\"services\"]", "[\"host\",\"sysinfo\",\"updates\",\"services\",\"docker\"]");
        if (proxmox is not null) _julos.SetAgent(FakeJulos.Heim, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson.Replace("\"rebootRequired\"", "\"proxmox\":" + proxmox + ",\"rebootRequired\""));
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/processes", 200, $$"""{"processes":[{"pid":7,"ppid":0,"name":"{{program}}","user":"root","state":"S","cpu":0.0,"rss":1,"threads":1,"start":1700000000,"nice":0,"cmd":""}],"count":1,"truncated":{{(cut ? "true" : "false")}}}""");
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/poweroff", 200, """{"accepted":true}""");
        var html = (await Page("/machines/" + FakeJulos.Heim + "/shutdown")).Split("<main")[^1];
        if (why is null) Assert.True(html.Contains("name=\"confirm\""), html);
        else { Assert.Contains(why, html); Assert.DoesNotContain("name=\"confirm\"", html); }
        // the order goes past the page: the service itself decides
        var form = Regex.Match(await Page("/"), "<input type=\"hidden\" name=\"([^\"]*)\" value=\"([^\"]*)\"");
        var request = _kit.Get("/machines/" + FakeJulos.Heim + "/shutdown", _token);
        request.Method = HttpMethod.Post;
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        request.Content = new FormUrlEncodedContent([new(form.Groups[1].Value, form.Groups[2].Value), new("confirm", "1")]);
        var answer = await _kit.Client.SendAsync(request);
        Assert.Equal(why is null ? 1 : 0, _julos.Orders.Count(o => o.Path == "/v1/host/poweroff"));
        if (why is not null) Assert.Contains(why, await answer.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_menu_badge_is_right_on_the_first_page_after_the_start()
    {
        await _kit.App.Services.GetRequiredService<Rechner.Updates.FirstCounts>().TickAsync(TestContext.Current.CancellationToken);
        var first = Badge(await Page("/"));
        Assert.Equal(Badge(await Page("/updates")), first);
        Assert.NotEqual("", first);
        static string Badge(string html) => Regex.Match(html, "(?s)href=\"/updates\".*?class=\"nav-badge[^>]*>(?:<[^>]+>)*([0-9]+)").Groups[1].Value;
    }

    // ---- the data of JulOS on the pages -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/leistung?host=abc", "/performance?host=abc")]
    [InlineData("/prozesse", "/processes")]
    [InlineData("/dienste", "/services")]
    public async Task An_address_of_before_leads_to_its_page(string old, string page)
    {
        var response = await _kit.Client.SendAsync(_kit.Get(old, _token));
        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal(page, response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_machines_of_JulOS_are_on_every_page()
    {
        foreach (var url in Pages)
        {
            var html = await Page(url);
            Assert.Contains("Server", html);
            Assert.DoesNotContain("Home server", html);                       // not the made-up ones
        }
        Assert.Contains("Debian GNU/Linux 13", await Page("/processes"));
        var processes = await Page("/processes?host=" + FakeJulos.Heim);
        Assert.Contains("backup-job", processes);
        Assert.Contains("dotnet", processes);
        Assert.Contains("rsyslog", await Page("/services?host=" + FakeJulos.Heim));
        var updates = await Page("/updates/system:" + FakeJulos.Heim);
        Assert.Contains("openssl", updates);
        Assert.Contains("linux-image-amd64", updates);
        var perf = await Page("/performance?host=" + FakeJulos.Heim);
        Assert.Contains("/backup", perf);
    }

    [Fact]
    public async Task A_panel_opened_from_a_searched_list_keeps_the_search()
    {
        var list = await Page("/processes?host=" + FakeJulos.Heim + "&q=curl");
        Assert.Matches("href=\"/processes\\?host=" + FakeJulos.Heim + "&amp;q=curl&amp;panel=[0-9a-f-]+\"", list);
    }

    [Fact]
    public async Task No_list_at_all_is_not_said_to_be_a_search_without_a_hit()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/processes", 200, """{"processes":[],"count":0,"truncated":false}""");
        var html = await Page("/processes?host=" + FakeJulos.Heim);
        Assert.Contains("No processes known", html);
        Assert.DoesNotContain("Change the search or the filter.", html);
    }

    [Fact]
    public async Task The_command_line_stands_in_the_panel_of_the_signed_in_person_and_nowhere_in_a_log()
    {
        var list = await Page("/processes?host=" + FakeJulos.Heim);
        Assert.DoesNotContain("hunter2", list);                               // the list shows no command line
        // the panel of curl: the address of its row, which the page itself gives
        var href = System.Text.RegularExpressions.Regex.Match(list, "href=\"(/processes\\?host=" + FakeJulos.Heim + "&amp;panel=[0-9a-f-]+)\"[^>]*>curl").Groups[1].Value.Replace("&amp;", "&");
        Assert.NotEmpty(href);
        Assert.Contains("curl -u ada:hunter2", await Page(href));
        // without a session nothing is shown
        var anonymous = await _kit.Client.GetAsync(href);
        Assert.DoesNotContain("hunter2", await anonymous.Content.ReadAsStringAsync());
        Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
    }

    // ---- JulOS itself ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task No_JulOS_in_production_says_so_on_every_page()
    {
        _link.Connected = false;
        foreach (var url in Pages)
        {
            var html = await Page(url);
            Assert.Contains("No JulOS connected", html);
            Assert.Contains("An agent of its own is coming soon", html);
            Assert.Contains("/settings/connections", html);
        }
    }

    [Fact]
    public async Task A_connection_without_the_rights_is_not_permitted_on_every_page()
    {
        _link.Scopes = ["ai"];
        foreach (var url in Pages) Assert.Contains("Not permitted", await Page(url));
    }

    [Fact]
    public async Task A_key_JulOS_refuses_is_not_permitted_on_every_page()
    {
        _julos.HostsFail = (401, "");
        foreach (var url in Pages) Assert.Contains("Not permitted", await Page(url));
    }

    [Fact]
    public async Task JulOS_that_does_not_answer_says_so_on_every_page()
    {
        _link.BaseUrl = "http://127.0.0.1:1";
        foreach (var url in Pages) Assert.Contains("JulOS does not answer", await Page(url));
    }

    [Fact]
    public async Task A_person_JulOS_does_not_know_says_so_on_every_page()
    {
        _person.Value = null;
        foreach (var url in Pages) Assert.Contains("Sign in through JulOS to see your machines.", await Page(url));
    }

    [Fact]
    public async Task Two_people_see_only_their_own_machines_on_every_page_and_an_id_of_the_other_gives_nothing()
    {
        const string Mine = "00000000-0000-7000-8000-0000000000c1";
        _julos.HostsOf["person-sub-0002"] = $$$"""{"hosts":[{"id":"{{{Mine}}}","name":"Second box","hostname":"x.example.com","os":"Debian 13","agent":{"online":true,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo","updates","services"],"lastSeen":"2026-12-07T10:00:00Z"}}]}""";
        foreach (var path in new[] { "/v1/host/sysinfo", "/v1/host/processes", "/v1/host/units", "/v1/host/updates" })
            _julos.SetAgent(Mine, path, 200, path switch { "/v1/host/sysinfo" => FakeJulos.SysinfoJson, "/v1/host/processes" => FakeJulos.ProcessesJson.Replace("backup-job", "second-job"), "/v1/host/units" => FakeJulos.UnitsJson, _ => FakeJulos.UpdatesJson });
        var second = await _kit.AddPersonAsync("Second Person", "admin");
        _person.ByUser[second.Id] = "person-sub-0002";
        var secondToken = second.Token;
        async Task<string> As(string token, string url)
        {
            var request = _kit.Get(url, token);
            request.Headers.Add("Accept-Language", "en");
            var response = await _kit.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
        foreach (var url in Pages)
        {
            Assert.DoesNotContain("Second box", await As(_token, url));
            Assert.DoesNotContain("Spare", await As(secondToken, url));
        }
        Assert.Contains("Second box", await As(secondToken, "/processes"));
        // the first person's machine by its id, asked by the second: their own machine is shown, never the other
        var guessed = await As(secondToken, "/processes?host=" + FakeJulos.Heim);
        Assert.DoesNotContain("backup-job", guessed.Replace("Second box", ""), StringComparison.Ordinal);
        Assert.DoesNotContain(_julos.Requests, r => r.Person == "person-sub-0002" && r.Path.Contains(FakeJulos.Heim));
        Assert.DoesNotContain("Server", await As(secondToken, "/performance?host=" + FakeJulos.Heim + "&range=24h"));
    }

    [Fact]
    public async Task No_machines_in_JulOS_says_so_on_every_page()
    {
        _julos.HostsJson = """{"hosts":[]}""";
        foreach (var url in Pages) Assert.Contains("JulOS knows no machine yet", await Page(url));
    }

    // ---- one machine -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_machine_without_an_agent_says_so_where_it_has_no_content()
    {
        foreach (var url in new[] { "/performance", "/processes", "/services" })
        {
            var html = await Page(url + "?host=" + FakeJulos.Spare);
            Assert.Contains("No agent runs on this machine", html);
            Assert.Contains("Spare", html);                                     // the machine bar stays
        }
        Assert.Contains("Unknown: no agent on the machine", await Page("/updates"));
    }

    [Fact]
    public async Task A_machine_that_is_off_says_so()
    {
        foreach (var url in new[] { "/performance", "/processes", "/services" })
            Assert.Contains("The agent is not connected", await Page(url + "?host=" + FakeJulos.Off));
        Assert.Contains("Unknown: the agent is not connected", await Page("/updates"));
    }

    [Fact]
    public async Task An_agent_too_old_for_the_processes_says_update_the_agent()
    {
        var html = await Page("/processes?host=" + FakeJulos.Old);
        Assert.Contains("Update the agent", html);
        Assert.Contains("older than 0.14.0", html);
        Assert.Contains("Old one", html);
        // the performance page still shows the machine, and says in the cores card that the agent does not tell them
        var perf = await Page("/performance?host=" + FakeJulos.Old);
        Assert.Contains("does not tell the load per core yet", perf);
    }

    [Fact]
    public async Task An_agent_that_does_not_allow_the_services_is_not_permitted_there_only()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/units", 403, """{"error":"not_permitted","need":"services"}""");
        var services = await Page("/services?host=" + FakeJulos.Heim);
        Assert.Contains("The agent does not allow this", services);
        Assert.DoesNotContain("/settings/connections", services);            // the agent's own refusal is not a matter of the connection to JulOS
        Assert.Contains("backup-job", await Page("/processes?host=" + FakeJulos.Heim));
    }

    [Fact]
    public async Task An_agent_that_answers_nothing_usable_is_unreadable_there_only()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/processes", 500, """{"error":"x"}""");
        Assert.Contains("Cannot be read", await Page("/processes?host=" + FakeJulos.Heim));
        Assert.Contains("ssh", await Page("/services?host=" + FakeJulos.Heim));
    }

    [Fact]
    public async Task The_menu_badge_counts_the_open_updates_of_JulOS()
    {
        await Page("/updates");
        var html = await Page("/processes");
        Assert.Matches("(?s)href=\"/updates\".*?3", html);
    }
}
