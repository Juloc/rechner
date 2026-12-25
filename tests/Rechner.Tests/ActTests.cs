using System.Net;
using System.Text.RegularExpressions;
using Base.Web;
using Rechner.Hosts;
using Microsoft.Extensions.DependencyInjection;

namespace Rechner.Tests;

/// <summary>
/// Shutting down, restarting and restarting a service on the made-up machines: only with <c>rechner.act</c> (on the page and in the service), only after the question's own post, each order in the history; and "Later" on the first page.
/// Nothing real is ever ordered: the only source is <see cref="FakeHosts"/> with its list of orders.
/// </summary>
public sealed partial class ActTests : IAsyncLifetime
{
    AppKit _kit = null!;
    string _admin = "", _viewer = "";

    [GeneratedRegex("name=\"__token\" value=\"([^\"]+)\"|name=\"([a-z_]*token[a-z_]*)\" value=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex Token();

    public async ValueTask InitializeAsync()
    {
        // a person who may look and start updates but not act
        _kit = await AppKit.StartAsync(background: false, services: null,
            options: o => o with { Roles = [.. o.Roles, new("viewer", new Base.Core.Localized("Viewer", "Zuschauer"), ["rechner.read", "rechner.update"])] });
        _admin = (await _kit.AddPersonAsync("Test Admin", "admin")).Token;
        _viewer = (await _kit.AddPersonAsync("Test Viewer", "viewer")).Token;
    }

    public async ValueTask DisposeAsync() => await _kit.DisposeAsync();

    FakeHosts Fake => _kit.App.Services.GetRequiredService<FakeHosts>();

    async Task<(HttpStatusCode Status, string Body)> Get(string url, string who)
    {
        var request = _kit.Get(url, who);
        request.Headers.Add("Accept-Language", "en");
        var response = await _kit.Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    async Task<HttpResponseMessage> Post(string url, string who, params (string, string)[] fields)
    {
        // the form token of this person, from a page that has a form
        var (_, html) = await Get("/", who);
        var token = Regex.Match(html, "<input type=\"hidden\" name=\"([^\"]*)\" value=\"([^\"]*)\"");
        var request = _kit.Get(url, who);
        request.Method = HttpMethod.Post;
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        request.Content = new FormUrlEncodedContent([new(token.Groups[1].Value, token.Groups[2].Value), .. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))]);
        return await _kit.Client.SendAsync(request);
    }

    [Fact]
    public async Task Without_rechner_act_there_is_no_icon_no_page_and_no_order()
    {
        var (_, html) = await Get("/", _viewer);
        Assert.DoesNotContain("/shutdown", html);
        Assert.DoesNotContain("/machines/heim/service", html);
        Assert.Contains("/machines/werk/shutdown", (await Get("/", _admin)).Body);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/machines/werk/shutdown", _viewer)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/machines/werk/shutdown", _viewer, ("confirm", "1"))).StatusCode);
        // the key of a service on the first page is a way to the services for them; its question and its post are refused
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/machines/heim/service?s=rsyslog", _viewer)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/machines/heim/service?s=rsyslog", _viewer, ("confirm", "1"))).StatusCode);
        Assert.Empty(Fake.Orders);
    }

    [Fact]
    public async Task A_machine_is_shut_down_only_by_the_post_of_the_question_and_it_stands_in_the_history()
    {
        var (status, question) = await Get("/machines/werk/shutdown", _admin);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("switched on at the device", question);
        Assert.DoesNotContain("JulOS", question.Split("<main")[^1]);
        Assert.Equal(HttpStatusCode.SeeOther, (await Post("/machines/werk/shutdown", _admin)).StatusCode);       // no "confirm": back to the question
        Assert.Empty(Fake.Orders);
        Assert.Equal(HttpStatusCode.SeeOther, (await Post("/machines/werk/shutdown", _admin, ("confirm", "1"))).StatusCode);
        Assert.Equal(["poweroff werk"], Fake.Orders);
        Assert.Equal(["machine.shutdown"], await _kit.ColumnAsync("select event from account_audit where event like 'machine.%'"));
    }

    [Fact]
    public async Task A_restart_and_a_service_restart_order_once_and_only_a_listed_service()
    {
        await Post("/machines/pve/restart", _admin, ("confirm", "1"));
        Assert.Contains("data-dialog", (await Get("/", _admin)).Body);
        // the first page orders nothing by itself, and the question's page only by its own post
        await Post("/", _admin, ("do", "service"), ("host", "heim"), ("unit", "rsyslog"));
        await Post("/machines/heim/service?s=rsyslog", _admin);
        Assert.Equal(["reboot pve"], Fake.Orders);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await Post("/machines/heim/service?s=no-such-unit", _admin, ("confirm", "1"))).StatusCode);
        var sent = await Post("/machines/heim/service?s=rsyslog", _admin, ("confirm", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, sent.StatusCode);
        Assert.Contains("power.service_sent", string.Join(';', sent.Headers.GetValues("Set-Cookie")));
        for (var i = 0; i < 50 && Fake.Orders.Count < 2; i++) await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(["reboot pve", "service heim rsyslog"], Fake.Orders);
        Assert.Equal(["machine.restart", "service.restart"], await _kit.ColumnAsync("select event from account_audit where event like '%restart' order by id"));
    }

    [Fact]
    public async Task The_question_for_a_machine_that_others_run_on_says_they_go_off_too()
    {
        string Question(string html) => html.Split("<main")[^1];
        var pve = Question((await Get("/machines/pve/restart", _admin)).Body);
        Assert.Contains("go off with it", pve);
        Assert.DoesNotContain("JulOS", pve);
        Assert.DoesNotContain("All machines", Question((await Get("/machines/werk/restart", _admin)).Body));
    }

    [Fact]
    public async Task Every_tile_of_every_machine_opens_also_when_the_chosen_one_is_a_warning()
    {
        foreach (var id in new[] { "heim", "werk", "pve" })
            foreach (var tile in new[] { "cpu", "mem", "temp", "disk0", "disk1" })
                Assert.True((await Get("/performance?host=" + id + "&tile=" + tile, _admin)).Status == HttpStatusCode.OK, id + " " + tile);
    }

    [Theory]
    [InlineData("pve", "No shutdown: other machines run here", "Other machines run here.")]
    [InlineData("heim", "No shutdown: Docker and maybe JulOS run here", "Docker and maybe JulOS run here.")]
    public async Task A_machine_that_others_or_JulOS_may_run_on_is_never_shut_down_and_says_why(string id, string menu, string why)
    {
        Assert.Contains(menu, (await Get("/", _admin)).Body);
        Assert.Contains(menu, (await Get("/performance?host=" + id, _admin)).Body);
        var page = (await Get("/machines/" + id + "/shutdown", _admin)).Body.Split("<main")[^1];
        Assert.Contains(why, page);
        Assert.DoesNotContain("name=\"confirm\"", page);
        // the service refuses it, not only the page
        var answer = await Post("/machines/" + id + "/shutdown", _admin, ("confirm", "1"));
        Assert.NotEqual(HttpStatusCode.SeeOther, answer.StatusCode);
        Assert.Contains(why, await answer.Content.ReadAsStringAsync());
        Assert.Empty(Fake.Orders);
        // the restart stays as it was
        Assert.Contains("name=\"confirm\"", (await Get("/machines/" + id + "/restart", _admin)).Body);
    }

    [Fact]
    public async Task After_an_order_the_person_is_back_on_the_page_they_came_from_and_never_on_an_address_of_the_request()
    {
        Assert.Contains("/machines/pve/shutdown?from=services", (await Get("/services?host=pve", _admin)).Body);
        Assert.DoesNotContain("/soon/shutdown", (await Get("/performance?host=heim", _admin)).Body);
        Assert.DoesNotContain("/machines/", (await Get("/performance?host=heim", _viewer)).Body);
        Assert.DoesNotContain("/soon/restart-service", (await Get("/services?host=heim", _viewer)).Body);
        async Task<string> Back(string url) => (await Post(url, _admin, ("confirm", "1"))).Headers.Location!.OriginalString;
        Assert.Equal("/services?host=pve", await Back("/machines/pve/restart?from=services"));
        Assert.Equal("/", await Back("/machines/pve/restart?from=https://example.com/x"));
        Assert.Equal("/", await Back("/machines/pve/restart?from=//example.com"));
    }

    [Fact]
    public async Task Later_takes_a_need_away_for_the_person_and_undo_brings_it_back()
    {
        var (_, before) = await Get("/", _admin);
        var id = Regex.Match(before, "name=\"later\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(id);
        Assert.Equal(HttpStatusCode.SeeOther, (await Post("/", _admin, ("later", id))).StatusCode);
        var after = (await Get("/", _admin)).Body;
        Assert.DoesNotContain(id, after);
        Assert.Contains("1 put off", after);
        Assert.Contains(id, (await Get("/", _viewer)).Body);                   // only for the one who pressed
        await Post("/?undo=" + id, _admin);
        Assert.Contains(id, (await Get("/", _admin)).Body);
    }

    [Fact]
    public async Task A_full_disk_is_explained_and_only_a_disk_of_an_own_machine()
    {
        Assert.Contains("/machines/heim/disk?m=%2Fbackup", (await Get("/?all=1", _viewer)).Body);
        var (status, page) = await Get("/machines/heim/disk?m=%2Fbackup", _viewer);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("of 2,000 GB free", page.Replace("2000", "2,000", StringComparison.Ordinal));
        Assert.Contains("What lies on this disk may stop then.", page);
        foreach (var mount in new[] { "%2F", "%2Ftank" }) Assert.Contains("Machines whose disk lies here may stop.", (await Get("/machines/pve/disk?m=" + mount, _viewer)).Body);
        Assert.Contains("/performance?host=heim&amp;tile=disk1", page);
        foreach (var url in new[] { "/machines/no-such/disk?m=%2F", "/machines/heim/disk?m=%2Fnowhere", "/machines/heim/disk", "/machines/win/disk?m=%2F" })
            Assert.Equal(HttpStatusCode.NotFound, (await Get(url, _admin)).Status);
    }
}
