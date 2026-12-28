using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace Rechner.Tests;

/// <summary>The updates pages on a made-up JulOS: the list, the detail and its poll door, the starts, who may do what and see what, and a connection without the right.</summary>
public sealed class UpdatesPagesTests : IAsyncLifetime
{
    FakeJulos _julos = null!;
    FakeLink _link = null!;
    FakePerson _person = null!;
    AppKit _kit = null!;
    string _token = "";

    const string Agent = "agent:" + FakeJulos.Heim;

    public async ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _link = new FakeLink(_julos) { Scopes = [HubDoor.Hosts, HubDoor.Agent, HubDoor.Updates] };
        _person = new FakePerson();
        _kit = await AppKit.StartAsync(background: false, services =>
        {
            services.AddSingleton(new FakeAllowed(false));
            services.AddSingleton<IHubLink>(_link);
            services.AddSingleton<IHubPerson>(_person);
        }, o => o with { Roles = [.. o.Roles, new AppRole("viewer", new Localized("Viewer", "Ansehen"), ["rechner.read"])] });
        _token = (await _kit.AddPersonAsync("Test Admin", "admin")).Token;
    }

    public async ValueTask DisposeAsync()
    {
        await _kit.DisposeAsync();
        await _julos.DisposeAsync();
    }

    async Task<(HttpStatusCode Status, string Body)> Get(string url, string? token = null)
    {
        var request = _kit.Get(url, token ?? _token);
        request.Headers.Add("Accept-Language", "en");
        var response = await _kit.Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    async Task<string> Page(string url, string? token = null)
    {
        var (status, body) = await Get(url, token);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    async Task<HttpResponseMessage> Post(string url, string token, params (string Name, string Value)[] fields)
    {
        var request = _kit.Get(url, token);
        request.Method = HttpMethod.Post;
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        request.Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value)));
        return await _kit.Client.SendAsync(request);
    }

    // the token of the session, read from a form the page wrote
    async Task<(string, string)> FormToken(string token)
    {
        var html = await Page("/updates", token);
        var found = Regex.Match(html, "name=\"" + RequestChecks.TokenField + "\" value=\"([^\"]+)\"");
        Assert.True(found.Success, "no form on the page");
        return (RequestChecks.TokenField, found.Groups[1].Value);
    }

    [Fact]
    public async Task The_list_shows_every_update_by_machine_with_buttons_only_where_one_may_start()
    {
        var html = await Page("/updates");
        foreach (var words in new[] { "Todo", "Notes", "JulOS agent", "Debian system", "3 packages", "Update all agents", "Check for updates" })
            Assert.Contains(words, html);
        Assert.DoesNotContain("name=\"id\" value=\"julos\"", html);
        Assert.Contains("name=\"id\" value=\"app:todo\"", html);
        Assert.Contains("href=\"/updates/system:" + FakeJulos.Heim + "/install\"", html);      // the system packages ask first
        Assert.DoesNotContain("Apps und JulOS", html);
        // the update without a button says so on its own page, in one quiet line
        var bare = await Page("/updates/julos");
        Assert.Contains("This update has no button yet.", bare);
        // nothing to start there: the bar only skips it, and looking again stands on the list
        Assert.DoesNotContain("det-go", bare);
        Assert.Contains("id=\"det-skip-lines\"", bare);      // a line of the phone's "⋮"
        Assert.DoesNotContain("det-search", bare);
    }

    [Fact]
    public async Task A_put_back_update_keeps_a_key_to_try_again()
    {
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"state\":\"ready\",\"startable\":true},\n  {\"id\":\"app:notes\"", "\"state\":\"put_back\",\"startable\":true},\n  {\"id\":\"app:notes\"");
        Assert.Contains("put_back", _julos.UpdatesList);
        var html = await Page("/updates");
        Assert.Contains("Try again", html);
        Assert.Contains("name=\"id\" value=\"app:todo\"", html);
    }

    [Fact]
    public async Task With_nothing_to_start_looking_again_is_the_button_itself()
    {
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"startable\":true", "\"startable\":false").Replace("\"state\":\"ready\"}", "\"state\":\"ready\",\"startable\":false}");
        var html = await Page("/updates");
        Assert.DoesNotContain("Update all", html);
        Assert.Contains("id=\"upd-search-top-acts\"", html);
        Assert.DoesNotContain("upd-all", html);
        Assert.DoesNotContain("page-more-btn", html);
    }

    [Fact]
    public async Task A_running_one_shows_its_step_and_the_detail_and_the_poll_show_the_five()
    {
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"state\":\"ready\",\"startable\":true},\n  {\"id\":\"app:notes\"", "\"state\":\"running\",\"jobId\":\"" + FakeJulos.JobId + "\"},\n  {\"id\":\"app:notes\"");
        Assert.Contains("\"running\"", _julos.UpdatesList);
        var list = await Page("/updates");
        Assert.Contains("Install", list);
        var detail = await Page("/updates/app:todo");
        foreach (var words in new[] { "Back up", "Download", "Restart", "Enter the new version", "Safety net", "data-src=\"/updates/flow?id=app%3Atodo" }) Assert.Contains(words, detail);
        var (status, json) = await Get("/updates/app:todo/steps");
        Assert.Equal(HttpStatusCode.OK, status);
        var view = StepTimelineView.FromJson(json);
        Assert.Equal("running", view.State);
        Assert.Equal("running", view.Steps[2].State);
        Assert.Equal("Keep the running version", view.Steps[0].Lines![0].Text);
        Assert.Equal("door mystery", view.Steps[4].Lines![1].Text);                     // a key the app does not know keeps the door's text
    }

    [Fact]
    public async Task Before_a_start_every_step_and_line_waits()
    {
        var view = StepTimelineView.FromJson((await Get("/updates/app:todo/steps")).Body);
        Assert.Equal("ready", view.State);
        Assert.All(view.Steps, s => Assert.Equal("wait", s.State));
        Assert.All(view.Steps.SelectMany(s => s.Lines!), l => Assert.Equal("wait", l.State));
        Assert.Contains("Check the address", view.Steps[4].Lines!.Select(l => l.Text));
    }

    [Fact]
    public async Task The_system_packages_of_a_machine_are_their_table()
    {
        var html = await Page("/updates/system:" + FakeJulos.Heim + "?q=ssl");
        var table = html[html.IndexOf("id=\"pakete\"", StringComparison.Ordinal)..];
        Assert.Contains("openssl", table);
        Assert.DoesNotContain("linux-image-amd64", table);
        Assert.Contains("linux-image-amd64", html);      // "What is in it" speaks of the whole update, never of the hits
    }

    [Fact]
    public async Task A_start_goes_out_once_and_all_takes_the_agents_alone()
    {
        var token = await FormToken(_token);
        var one = await Post("/updates", _token, token, ("id", "app:todo"));
        Assert.Equal(HttpStatusCode.SeeOther, one.StatusCode);
        Assert.Equal(["app:todo"], _julos.Started);
        _julos.Started.Clear();
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"state\":\"ready\",\"startable\":false", "\"state\":\"ready\",\"startable\":true");
        var all = await Post("/updates", _token, token, ("all", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, all.StatusCode);
        Assert.Equal([Agent], _julos.Started);          // no app and not JulOS, until the docker app can take all of them together
    }

    [Fact]
    public async Task A_refusal_says_why()
    {
        var token = await FormToken(_token);
        _julos.StartFails["app:todo"] = (409, "install_busy");
        var answer = await Post("/updates/app:todo", _token, token);
        Assert.Contains("installing something else", await answer.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_id_outside_the_own_list_can_neither_be_read_nor_started()
    {
        var token = await FormToken(_token);
        foreach (var url in new[] { "/updates/app:other", "/updates/system:00000000-0000-7000-8000-00000000ffff", "/updates/app:other/steps" })
            Assert.Equal(HttpStatusCode.NotFound, (await Get(url)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/updates", _token, token, ("id", "app:other"))).StatusCode);
        var second = await _kit.AddPersonAsync("Second Person", "admin");
        _person.ByUser[second.Id] = "person-sub-0002";
        _julos.HostsOf["person-sub-0002"] = """{"hosts":[]}""";
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/updates/app:todo", second.Token)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/updates/app:todo/steps", second.Token)).Status);
        Assert.Empty(_julos.Started);
    }

    [Fact]
    public async Task A_start_needs_the_permission_and_the_form_token()
    {
        var viewer = await _kit.AddPersonAsync("Viewer", "viewer");
        var html = await Page("/updates", viewer.Token);
        Assert.DoesNotContain("name=\"id\"", html);
        Assert.DoesNotContain("Update all", html);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/updates/app:todo", viewer.Token, await FormToken(viewer.Token))).StatusCode);
        var bare = await Post("/updates", _token, ("id", "app:todo"));
        Assert.Equal(HttpStatusCode.Forbidden, bare.StatusCode);
        Assert.Empty(_julos.Started);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _kit.Client.GetAsync("/updates/app:todo/steps")).StatusCode);
    }


    // the machine whose agent sees Docker is the one the apps run on
    void DockerHere() => _julos.HostsJson = FakeJulos.DefaultHosts.Replace("[\"host\",\"sysinfo\",\"updates\",\"services\"]", "[\"host\",\"sysinfo\",\"updates\",\"services\",\"docker\"]");

    [Theory]
    [InlineData("ghcr.io/example/todo:1.4.0-dev.2", false)]
    [InlineData("ghcr.io/example/todo:1.3.1", false)]
    [InlineData("ghcr.io/example/todo:1.3.0-dev.9", true)]
    public async Task An_app_rolled_out_past_the_store_is_never_started_and_only_shown_when_the_store_has_a_newer_one(string image, bool offered)
    {
        DockerHere();
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/docker", 200, "{\"available\":true,\"truncated\":false,\"containers\":[{\"name\":\"x\",\"state\":\"running\",\"project\":\"todo\",\"image\":\"" + image + "\"}]}");
        var html = await Page("/updates");
        Assert.Equal(offered, html.Contains("data-id=\"app:todo\""));
        if (offered) Assert.Contains("Not from the store", html);
        await Post("/updates", _token, await FormToken(_token), ("id", "app:todo"));
        Assert.Empty(_julos.Started);                                  // rolled out past the store: shown, never started
    }

    [Fact]
    public async Task When_what_runs_cannot_be_read_no_app_update_starts()
    {
        DockerHere();
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/docker", 200, """{"available":false,"reason":"error"}""");
        Assert.Contains("data-id=\"app:todo\"", await Page("/updates"));
        var refused = await Post("/updates", _token, await FormToken(_token), ("id", "app:todo"));
        Assert.Empty(_julos.Started);
        Assert.NotEqual(HttpStatusCode.Forbidden, refused.StatusCode);          // refused by the check, not for want of a form token
        await Post("/updates", _token, await FormToken(_token), ("all", "1"));
        Assert.DoesNotContain("app:todo", _julos.Started);
    }

    [Fact]
    public async Task An_app_the_store_put_in_starts_as_before()
    {
        DockerHere();
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/docker", 200, """{"available":true,"truncated":false,"containers":[{"name":"x","state":"running","project":"todo","image":"ghcr.io/example/todo@sha256:abcdef"}]}""");
        await Post("/updates", _token, await FormToken(_token), ("id", "app:todo"));
        Assert.Equal(["app:todo"], _julos.Started);
    }

    [Fact]
    public async Task The_overview_leads_to_JulOS_to_add_and_to_manage_a_machine_when_its_address_is_known()
    {
        Assert.DoesNotContain("/hosts/", await Page("/"));
        _link.Site = "https://os.example.com";
        var html = await Page("/");
        Assert.Contains("href=\"https://os.example.com/hosts/new\"", html);
        Assert.Contains("href=\"https://os.example.com/hosts/" + FakeJulos.Heim + "\"", html);
        Assert.Contains("href=\"https://os.example.com/hosts/" + FakeJulos.Off + "\"", html);          // also a machine that is off
    }

    [Fact]
    public async Task Without_the_right_the_packages_stay_and_one_notice_says_how_to_get_it()
    {
        _link.Scopes = [HubDoor.Hosts, HubDoor.Agent];
        Assert.Contains("href=\"/settings/connections\"", await Page("/updates"));
        _link.Site = "https://os.example.com";
        var html = await Page("/updates");
        Assert.Contains("href=\"https://os.example.com/store\"", html);
        Assert.Contains("Apps and agents are still missing", html);
        Assert.Contains("System packages", html);
        Assert.DoesNotContain("Todo", html);
        Assert.DoesNotContain("Everything is up to date", html);
        Assert.Contains("Server", await Page("/processes"));
    }

    [Fact]
    public async Task An_older_JulOS_reads_the_same()
    {
        _julos.UpdatesList = null;
        Assert.Contains("Apps and agents are still missing", await Page("/updates"));
    }
}
