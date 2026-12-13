using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Rechner.Hosts;

namespace Rechner.Tests;

/// <summary>
/// The actions on the pages, with the real app, its database and a made-up JulOS (<see cref="FakeJulos"/>): the question before the button, the button as the confirmation, the token and the origin (SEC-04), the permission to act (SEC-03), the machines of
/// another person (DATA-03), what the agent's refusal looks like, and the history. Texts are English (the person's language is the default).
/// </summary>
public sealed class ActionPagesTests : IAsyncLifetime
{
    const string Other = "person-sub-0002", Mine = "00000000-0000-7000-8000-0000000000c1";

    FakeJulos _julos = null!;
    FakeLink _link = null!;
    FakePerson _person = null!;
    AppKit _kit = null!;
    (Guid Id, string Token) _admin, _viewer, _second;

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
        }, AppKit.WithViewer);
        _admin = await _kit.AddPersonAsync("Test Admin", "admin");
        _viewer = await _kit.AddPersonAsync("Test Viewer", AppKit.Viewer);
        _second = await _kit.AddPersonAsync("Second Admin", "admin");
        _person.ByUser[_second.Id] = Other;
        _julos.HostsOf[Other] = $$"""{"hosts":[{"id":"{{Mine}}","name":"Second","hostname":"x.example.com","os":"Debian 13","agent":{"online":true,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo","updates","services"],"lastSeen":"2026-12-07T10:00:00Z"}}]}""";
        _julos.SetAgent(Mine, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson);
        _julos.SetAgent(Mine, "/v1/host/updates", 200, FakeJulos.UpdatesJson);
        _julos.SetAgent(Mine, "/v1/host/reboot", 200, """{"ok":true}""");
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/reboot", 200, """{"ok":true,"delay":5}""");
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/poweroff", 200, """{"ok":true,"delay":5}""");
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/service/restart", 200, """{"ok":true,"unit":"ssh.service"}""");
    }

    public async ValueTask DisposeAsync()
    {
        await _kit.DisposeAsync();
        await _julos.DisposeAsync();
    }

    static string Ask(string what, string host, string? unit = null, string? from = null) =>
        "/aktion/" + what + "?host=" + host + (unit is null ? "" : "&unit=" + unit) + (from is null ? "" : "&from=" + Uri.EscapeDataString(from));

    async Task<HttpResponseMessage> Get(string url, string token)
    {
        var request = _kit.Get(url, token);
        request.Headers.Add("Accept-Language", "en");
        return await _kit.Client.SendAsync(request);
    }

    /// <summary>The button of the question: the form's post with the session's token and the purpose of the step.</summary>
    Task<HttpResponseMessage> Press(string url, string token, string? purpose = RunAction.Purpose) =>
        _kit.PostAsync(url, token, url, purpose is null ? [] : new[] { ("_confirms", purpose) });

    IEnumerable<FakeJulos.Seen> Actions => _julos.Requests.Where(r => r.AgentMethod == "POST");

    // ---- the question ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_question_names_the_machine_and_the_action_and_a_visit_sends_nothing()
    {
        var reboot = await Get(Ask("reboot", FakeJulos.Heim, from: "/leistung"), _admin.Token);
        Assert.Equal(HttpStatusCode.OK, reboot.StatusCode);
        var html = await reboot.Content.ReadAsStringAsync();
        Assert.Contains("Restart the machine?", html);
        Assert.Contains("Server", html);
        Assert.Contains("name=\"_confirms\" value=\"rechner.act\"", html);                  // the button is the confirmation
        Assert.Contains("/leistung?host=" + FakeJulos.Heim, html);                           // Cancel leads back to where the person was
        var service = await (await Get(Ask("stop", FakeJulos.Heim, "ssh.service"), _admin.Token)).Content.ReadAsStringAsync();
        Assert.Contains("Stop the service?", service);
        Assert.Contains("ssh.service", service);
        Assert.Contains("Shut the machine down?", await (await Get(Ask("poweroff", FakeJulos.Heim), _admin.Token)).Content.ReadAsStringAsync());
        Assert.Empty(Actions);
        Assert.Empty(await _kit.ActionsAsync(_admin.Id));
    }

    [Fact]
    public async Task A_machine_that_is_off_or_has_no_agent_says_so_and_has_no_button()
    {
        foreach (var id in new[] { FakeJulos.Off, FakeJulos.Spare })
        {
            var response = await Get(Ask("reboot", id), _admin.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("name=\"_confirms\"", await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("format", FakeJulos.Heim, null)]                  // not an action
    [InlineData("restart", FakeJulos.Heim, null)]                 // a service action without its service
    [InlineData("reboot", FakeJulos.Heim, "ssh.service")]         // a power action with one
    [InlineData("restart", FakeJulos.Heim, "../x.service")]
    [InlineData("reboot", "no-such-machine", null)]
    public async Task What_is_no_action_or_no_machine_of_the_person_is_not_asked(string what, string host, string? unit)
    {
        var response = await Get(Ask(what, host, unit), _admin.Token);
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(Actions);
    }

    // ---- the button -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_button_sends_the_action_through_the_agent_door_and_writes_the_history_line_of_the_person()
    {
        var response = await Press(Ask("reboot", FakeJulos.Heim, from: "/leistung"), _admin.Token);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/leistung?host=" + FakeJulos.Heim, response.Headers.Location!.OriginalString);
        Assert.Contains("act.done.reboot", string.Join(";", response.Headers.GetValues("Set-Cookie")));
        var sent = Assert.Single(Actions);
        Assert.Equal("/v1/host/reboot", sent.AgentPath);
        Assert.Equal(FakeJulos.Sub, sent.Person);
        Assert.True(sent.KeyOk);
        var line = Assert.Single(await _kit.ActionsAsync(_admin.Id));
        Assert.Equal((ActionKind.Reboot, FakeJulos.Heim, "Server", ActionLog.Ok, ""), (line.Kind, line.HostId, line.HostName, line.Result, line.Target));
        Assert.Empty(await _kit.ActionsAsync(_viewer.Id));
        Assert.Empty(await _kit.ActionsAsync(_second.Id));
    }

    [Fact]
    public async Task A_service_action_sends_its_unit()
    {
        var response = await Press(Ask("restart", FakeJulos.Heim, "ssh.service"), _admin.Token);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/dienste?host=" + FakeJulos.Heim, response.Headers.Location!.OriginalString);          // a service action leads back to the services
        var sent = Assert.Single(Actions);
        Assert.Equal("/v1/host/service/restart", sent.AgentPath);
        using var body = JsonDocument.Parse(sent.AgentBody!);
        Assert.Equal("ssh.service", body.RootElement.GetProperty("unit").GetString());
        var line = Assert.Single(await _kit.ActionsAsync(_admin.Id));
        Assert.Equal((ActionKind.Restart, "ssh.service"), (line.Kind, line.Target));
    }

    [Fact]
    public async Task A_refusal_of_the_agent_is_told_and_written_as_a_line()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/poweroff", 403, """{"error":"not_permitted","need":"reboot"}""");
        var response = await Press(Ask("poweroff", FakeJulos.Heim), _admin.Token);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Contains("act.failed.notpermitted", string.Join(";", response.Headers.GetValues("Set-Cookie")));
        var line = Assert.Single(await _kit.ActionsAsync(_admin.Id));
        Assert.Equal((ActionKind.Poweroff, "notpermitted"), (line.Kind, line.Result));
        // the line of the next page says it in words
        var request = _kit.Get("/", _admin.Token);
        request.Headers.Add("Accept-Language", "en");
        request.Headers.Add("Cookie", string.Join(";", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        var page = await (await _kit.Client.SendAsync(request)).Content.ReadAsStringAsync();
        Assert.Contains("the agent does not allow that", page);
        Assert.Contains("Shut down: Server", page);
        Assert.Contains("Not allowed", page);
    }

    [Fact]
    public async Task The_history_is_on_the_overview_for_the_person_only()
    {
        Assert.DoesNotContain("Shut down: Server", await (await Get("/", _admin.Token)).Content.ReadAsStringAsync());
        await Press(Ask("poweroff", FakeJulos.Heim), _admin.Token);
        var mine = await (await Get("/", _admin.Token)).Content.ReadAsStringAsync();
        Assert.Contains("History", mine);
        Assert.Contains("Shut down: Server", mine);
        Assert.DoesNotContain("Shut down: Server", await (await Get("/", _second.Token)).Content.ReadAsStringAsync());
    }

    // ---- the guards -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_post_needs_the_token_and_the_own_origin()
    {
        var url = Ask("reboot", FakeJulos.Heim);
        Assert.Equal(HttpStatusCode.Forbidden, (await _kit.PostRawAsync(url, _admin.Token, [("_confirms", RunAction.Purpose)])).StatusCode);                     // no token
        Assert.Equal(HttpStatusCode.Forbidden, (await _kit.PostRawAsync(url, _admin.Token, [("_token", "not-the-token"), ("_confirms", RunAction.Purpose)])).StatusCode);
        var token = System.Text.RegularExpressions.Regex.Match(await (await Get(url, _admin.Token)).Content.ReadAsStringAsync(), "name=\"_token\" value=\"([^\"]+)\"").Groups[1].Value;
        var foreign = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent([KeyValuePair.Create("_token", token), KeyValuePair.Create("_confirms", RunAction.Purpose)]) };
        foreign.Headers.Add("Cookie", AppKit.SessionCookie(_admin.Token));
        foreign.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await _kit.Client.SendAsync(foreign)).StatusCode);
        Assert.Empty(Actions);
        Assert.Empty(await _kit.ActionsAsync(_admin.Id));
    }

    [Fact]
    public async Task A_post_that_is_not_the_confirming_button_leads_to_confirm_and_sends_nothing()
    {
        var response = await Press(Ask("reboot", FakeJulos.Heim), _admin.Token, purpose: null);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.StartsWith("/confirm", response.Headers.Location!.OriginalString);
        var other = await Press(Ask("reboot", FakeJulos.Heim), _admin.Token, purpose: "people.delete");        // the button of another step does not count
        Assert.StartsWith("/confirm", other.Headers.Location!.OriginalString);
        Assert.Empty(Actions);
        Assert.Empty(await _kit.ActionsAsync(_admin.Id));
    }

    [Fact]
    public async Task A_person_without_the_permission_to_act_gets_403_on_the_page_and_on_the_post_and_nothing_is_sent()
    {
        var url = Ask("reboot", FakeJulos.Heim);
        Assert.Equal(HttpStatusCode.OK, (await Get("/", _viewer.Token)).StatusCode);                  // may look
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(url, _viewer.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _kit.PostRawAsync(url, _viewer.Token, [("_confirms", RunAction.Purpose)])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Press(url, _viewer.Token)).StatusCode);
        Assert.Empty(Actions);
        Assert.Empty(await _kit.ActionsAsync(_viewer.Id));
    }

    [Fact]
    public void The_services_that_act_ask_for_the_permission_to_act_and_the_button()
    {
        using var scope = _kit.App.Services.CreateScope();
        var run = scope.ServiceProvider.GetRequiredService<RunAction>().Info;
        Assert.Equal(RechnerPermissions.Act, run.Permission);
        Assert.Equal(RunAction.Purpose, run.StepUp);
        Assert.Equal(Base.Service.Op.Execute, run.Op);
        Assert.Equal(RechnerPermissions.Act, scope.ServiceProvider.GetRequiredService<ReadActionTarget>().Info.Permission);
        Assert.Equal(RechnerPermissions.Read, scope.ServiceProvider.GetRequiredService<ReadActions>().Info.Permission);
        Assert.NotEqual(RechnerPermissions.Read, RechnerPermissions.Act);
    }

    [Fact]
    public async Task The_machine_of_another_person_is_not_found_and_nothing_is_sent_or_written()
    {
        // the second person guesses the id of the first person's machine (for the question and for the button), and the first the second's
        foreach (var (token, id, who) in new[] { (_second.Token, FakeJulos.Heim, _second.Id), (_admin.Token, Mine, _admin.Id) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Get(Ask("reboot", id), token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Press(Ask("reboot", id), token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Press(Ask("restart", id, "ssh.service"), token)).StatusCode);
            Assert.Empty(await _kit.ActionsAsync(who));
        }
        Assert.Empty(Actions);
        // their own machine works, with their own header
        Assert.Equal(HttpStatusCode.SeeOther, (await Press(Ask("reboot", Mine), _second.Token)).StatusCode);
        Assert.Equal(Other, Assert.Single(Actions).Person);
        Assert.Single(await _kit.ActionsAsync(_second.Id));
        Assert.Empty(await _kit.ActionsAsync(_admin.Id));
    }

    // ---- the places that lead to the questions ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_icons_and_the_rows_lead_to_the_question_and_not_to_the_page_that_says_later()
    {
        var host = "host=" + FakeJulos.Heim;
        var overview = await (await Get("/", _admin.Token)).Content.ReadAsStringAsync();
        Assert.Contains("/aktion/reboot?from=%2F&amp;" + host, overview);
        Assert.Contains("/aktion/poweroff?from=%2F&amp;" + host, overview);
        foreach (var page in new[] { "/leistung", "/prozesse", "/dienste", "/updates" })
        {
            var html = await (await Get(page + "?" + host, _admin.Token)).Content.ReadAsStringAsync();
            Assert.Contains("/aktion/reboot?" + host + "&amp;from=" + Uri.EscapeDataString(page), html);
            Assert.Contains("/aktion/poweroff?" + host + "&amp;from=" + Uri.EscapeDataString(page), html);
            Assert.DoesNotContain("/soon/restart", html);
            Assert.DoesNotContain("/soon/shutdown", html);
        }
        var services = await (await Get("/dienste?" + host, _admin.Token)).Content.ReadAsStringAsync();
        Assert.Contains("/aktion/restart?from=%2Fdienste&amp;" + host + "&amp;unit=ssh.service", services);
        Assert.Contains("/aktion/stop?from=%2Fdienste&amp;" + host + "&amp;unit=ssh.service", services);            // running: stop
        Assert.Contains("/aktion/start?from=%2Fdienste&amp;" + host + "&amp;unit=apt-daily.service", services);     // off: start
        Assert.DoesNotContain("/soon/stop", services);
        Assert.DoesNotContain("/soon/restart-service", services);
        Assert.Contains("/soon/logs", services);                                                                      // not built here
    }
}
