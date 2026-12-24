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

/// <summary>Installing system packages and refreshing package lists on a made-up JulOS: who may, the question before, one install per machine, how each answer ends, following a job, and the daily refresh.</summary>
public sealed class SystemUpdatesTests : IAsyncLifetime
{
    FakeJulos _julos = null!;
    FakeLink _link = null!;
    FakePerson _person = null!;
    AppKit _kit = null!;
    string _token = "";

    const string Row = "system:" + FakeJulos.Heim;
    const string Detail = "/updates/" + Row;
    const string Question = Detail + "/install";
    const string Processes = "/v1/host/processes", Install = "/v1/host/updates/install", Refresh = "/v1/host/updates/refresh", Jobs = "/v1/host/jobs", Packages = "/v1/host/updates";

    public async ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _julos.SetAgent(FakeJulos.Heim, Install, 200, """{"ok":true}""");
        _julos.SetAgent(FakeJulos.Heim, Refresh, 200, """{"ok":true}""");
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, """{"jobs":[]}""");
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

    async Task<(string, string)> FormToken(string? token = null)
    {
        var html = await Page("/updates", token);
        var found = Regex.Match(html, "name=\"" + RequestChecks.TokenField + "\" value=\"([^\"]+)\"");
        Assert.True(found.Success, "no form on the page");
        return (RequestChecks.TokenField, found.Groups[1].Value);
    }

    // the question's own form, with what it showed
    async Task<(string, string)[]> Asked()
    {
        var html = await Page(Question);
        var fields = new List<(string, string)> { ("confirm", "1") };
        foreach (var name in new[] { "shown", "restart", "containers" })
            if (Regex.Match(html, "name=\"" + name + "\" value=\"([^\"]*)\"") is { Success: true } found) fields.Add((name, found.Groups[1].Value));
        return [.. fields];
    }

    async Task<HttpResponseMessage> Send((string, string)[] asked) => await Post(Question, _token, [await FormToken(), .. asked]);

    async Task<HttpResponseMessage> Confirm() => await Send(await Asked());

    Task<List<string>> States() => _kit.ColumnAsync("select state || ' ' || coalesce(code, '-') from system_updates order by started_at");

    Task<List<string>> JobIds() => _kit.ColumnAsync("select replace(id::text, '-', '') from system_updates order by started_at");

    int Ordered(string path) => _julos.Orders.Count(o => o.Path == path);

    SystemUpdateFollower Follower(TimeSpan later = default)
    {
        // a new one with a source of its own: what Rechner holds after it was restarted
        var time = new Later(later);
        var source = new JulosHosts(_link, TimeProvider.System, NullLogger<JulosHosts>.Instance);
        var db = _kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        return new SystemUpdateFollower(source, db, new WaitingCounts(time), time, NullLogger<SystemUpdateFollower>.Instance);
    }

    sealed class Later(TimeSpan by) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + by;
    }

    [Fact]
    public async Task Over_the_list_a_changed_package_list_brings_the_card_back_and_not_a_redirect()
    {
        var token = await FormToken();
        var request = _kit.Get(Question, _token);
        request.Method = HttpMethod.Post;
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        request.Headers.Add("X-Base-Dialog", "1");
        request.Content = new FormUrlEncodedContent(new[] { token, ("confirm", "1"), ("shown", "other"), ("restart", "0"), ("containers", "0") }.Select(f => KeyValuePair.Create(f.Item1, f.Item2)));
        var answer = await _kit.Client.SendAsync(request);
        Assert.NotEqual(HttpStatusCode.SeeOther, answer.StatusCode);
        var body = await answer.Content.ReadAsStringAsync();
        Assert.Contains("has changed since you saw it", body);
        Assert.Contains("name=\"confirm\"", body);
        Assert.Empty(await States());
    }

    [Fact]
    public async Task The_button_leads_to_a_question_and_only_its_own_form_starts()
    {
        var token = await FormToken();
        var list = await Post("/updates", _token, token, ("id", Row));
        Assert.Equal(HttpStatusCode.SeeOther, list.StatusCode);
        Assert.Equal(Question, list.Headers.Location!.OriginalString);
        var question = await Page(Question);
        foreach (var words in new[] { "3 packages on Server", "1 of them closes a security hole", "installed together", "will need a restart", "never restarts it" }) Assert.Contains(words, question);
        Assert.DoesNotContain("Docker is among them", question);
        var bare = await Post(Question, _token, token);
        Assert.Equal(HttpStatusCode.SeeOther, bare.StatusCode);
        await Post(Detail, _token, token);
        Assert.Equal(0, Ordered(Install));
        Assert.Empty(await States());

        var go = await Confirm();
        Assert.Equal(HttpStatusCode.SeeOther, go.StatusCode);
        var order = Assert.Single(_julos.Orders, o => o.Path == Install);
        Assert.True(order.Body.GetProperty("all").GetBoolean());
        var job = order.Body.GetProperty("job").GetString()!;
        Assert.Matches("^[0-9a-f]{32}$", job);
        Assert.Equal([job], await JobIds());
        Assert.Equal(["running -"], await States());
        Assert.Contains("openssl", Assert.Single(await _kit.ColumnAsync("select packages::text from system_updates")));
    }

    [Fact]
    public async Task With_docker_among_them_the_question_says_everything_is_away_for_a_moment()
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"name\":\"curl\"", "\"name\":\"docker-ce\""));
        Assert.Contains("Docker is among them", await Page(Question));
    }

    [Fact]
    public async Task Two_starts_give_one_row_and_one_order()
    {
        var asked = await Asked();
        await Send(asked);
        var second = await Send(asked);
        Assert.Contains("running already", await second.Content.ReadAsStringAsync());
        Assert.Single(await States());
        Assert.Equal(1, Ordered(Install));
    }

    [Fact]
    public async Task A_refusal_of_the_agent_ends_the_row()
    {
        _julos.SetAgent(FakeJulos.Heim, Install, 403, """{"error":"not_permitted","need":"updates"}""");
        var answer = await Confirm();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.StatusCode);       // the question again, with the reason
        Assert.Equal(["failed not_permitted"], await States());
    }

    [Fact]
    public async Task A_busy_agent_keeps_no_row_and_leaves_the_last_result()
    {
        _julos.SetAgent(FakeJulos.Heim, Install, 403, """{"error":"not_permitted"}""");
        await Confirm();
        _julos.SetAgent(FakeJulos.Heim, Install, 409, """{"error":"busy"}""");
        var answer = await Confirm();
        Assert.Contains("Another job runs on this machine", await answer.Content.ReadAsStringAsync());
        Assert.Equal(["failed not_permitted"], await States());
    }

    [Fact]
    public async Task A_start_waits_for_no_other_writing_job_of_this_app()
    {
        // lists old enough for the daily refresh, not old enough to refuse a start
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"listsAgeSeconds\":90000"));
        var asked = await Asked();
        using (await _kit.App.Services.GetRequiredService<MachineLocks>().TryEnter(FakeJulos.Heim, TimeSpan.Zero, default))
        {
            var answer = await Send(asked);
            Assert.Contains("Another job runs on this machine", await answer.Content.ReadAsStringAsync());
            await _kit.App.Services.GetRequiredService<ListRefresher>().TickAsync(default);
        }
        Assert.Empty(_julos.Orders);
        Assert.Empty(await States());
    }

    [Fact]
    public async Task No_agent_proves_nothing_started_and_ends_the_row()
    {
        _julos.FailPath(FakeJulos.Heim, Install, 409, "no_agent");
        await Confirm();
        Assert.Equal(["failed offline"], await States());
    }

    [Theory]
    [InlineData(409, "agent_offline")]
    [InlineData(504, "agent_timeout")]
    [InlineData(502, "agent_bad_answer")]
    public async Task Without_an_answer_the_row_stays_open_and_ends_as_not_started_when_the_agent_does_not_know_the_job(int status, string code)
    {
        _julos.FailPath(FakeJulos.Heim, Install, status, code);
        var asked = await Asked();
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(asked)).StatusCode);
        Assert.Equal(["running -"], await States());
        await Follower().TickAsync(default);
        Assert.Equal(["running -"], await States());                    // it may still be on its way
        await Follower(TimeSpan.FromMinutes(1)).TickAsync(default);
        Assert.Equal(["failed not_started"], await States());
        await Send(asked);                                              // and may be started again at once
        Assert.Equal(2, (await States()).Count);
        Assert.Equal(2, Ordered(Install));
    }

    [Fact]
    public async Task Packages_left_after_a_good_job_are_named_as_held_back()
    {
        await Confirm();
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "done", 3, 3, """{"ok":true}"""));
        await Follower().TickAsync(default);
        Assert.Equal(["done ok"], await States());
        var page = await Page(Detail);
        Assert.Contains("3 packages were held back", page);
        var view = StepTimelineView.FromJson((await Get(Detail + "/steps")).Body);
        // no step's time was measured: each says so, and the page writes a dash, never 0:00
        Assert.All(view.Steps, s => Assert.True(s is { Untimed: true, Seconds: 0 }));
        Assert.DoesNotContain("0:00", page);
    }

    [Fact]
    public async Task Half_set_up_packages_are_never_up_to_date()
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"broken":["openssl"]}""");
        Settled("openssl");
        var list = await Page("/updates");
        Assert.Contains("Half set up", list);
        Assert.Contains("href=\"" + Detail + "\"", list);
        Assert.DoesNotContain("Up to date: Server", list);
        Assert.Contains("have to be repaired", await Page(Detail));
    }

    [Theory]
    [InlineData(RunStates.Failed)]
    [InlineData(RunStates.Unknown)]
    public void A_run_that_did_not_work_keeps_its_row_without_packages(string state)
    {
        var now = DateTimeOffset.UtcNow;
        var run = new SystemRun(Guid.CreateVersion7(), "a", "p", Guid.CreateVersion7(), now.AddMinutes(-9), now, [], 0, 3, state, "lost", false);
        var row = BoardRules.SystemRow(new HostUpdates("a", "a box", HostState.On, CopyKind.Unknown, 0, 0, false, []), run, now);
        Assert.Equal(state == RunStates.Unknown ? UpdateStates.Unknown : UpdateStates.Failed, row.State);
        Assert.Equal("broken", SystemRunRules.Why(new HostUpdates("a", "a box", HostState.On, CopyKind.Unknown, 0, 0, false, [], Broken: true)));
    }

    [Theory]
    [InlineData("\"name\":\"curl\"", "\"name\":\"wget\"")]                       // another package
    [InlineData("8.14.1-3", "8.14.1-4")]                                        // another version
    [InlineData("\"name\":\"curl\"", "\"name\":\"containerd\"")]                 // docker comes in
    [InlineData("linux-image-amd64", "less")]                                   // no restart any more
    public async Task A_start_that_would_not_be_what_was_shown_asks_again(string from, string to)
    {
        var asked = await Asked();
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace(from, to));
        var answer = await Send(asked);
        Assert.Equal(HttpStatusCode.SeeOther, answer.StatusCode);
        Assert.Equal(Question + "?changed=1", answer.Headers.Location!.OriginalString);
        Assert.Equal(0, Ordered(Install));
        Assert.Contains("has changed since you saw it", await Page(Question + "?changed=1"));
        await Confirm();
        Assert.Equal(1, Ordered(Install));
    }

    [Fact]
    public async Task Fewer_packages_than_shown_are_installed()
    {
        var asked = await Asked();
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":1,"packages":[{"name":"linux-image-amd64","from":"6.12.5-1","to":"6.12.6-1"}]}""");
        await Send(asked);
        Assert.Equal(1, Ordered(Install));
    }

    [Fact]
    public async Task The_row_is_followed_after_a_restart_and_done_only_with_a_fresh_reading()
    {
        await Confirm();
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "running", 1));
        await Follower().TickAsync(default);
        Assert.Equal(["1"], await _kit.ColumnAsync("select done from system_updates"));
        var page = await Page(Detail);
        foreach (var words in new[] { "Set up the packages", "You restart the machine yourself when it is needed.", "There is no automatic way back", "data-src=\"/updates/flow?id=system%3A" }) Assert.Contains(words, page);
        Assert.DoesNotContain("A restart is still needed", page);      // only at the end, and only when true
        // what a script puts into the page never carries the refresh of the page without script
        foreach (var part in new[] { "/updates/flow?id=system%3A" + FakeJulos.Heim, "/updates/live" }) Assert.DoesNotContain("http-equiv", await Page(part));
        var view = StepTimelineView.FromJson((await Get(Detail + "/steps")).Body);
        Assert.Equal("running", view.State);
        Assert.Equal("running", view.Steps[2].State);
        Assert.Equal((1L, 3L), (view.Steps[2].Meter!.Value.Done, view.Steps[2].Meter!.Value.Total));

        // the job ended well, but the packages cannot be read: not done yet
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "done", 3, 3, """{"ok":true,"rebootRequired":true}"""));
        _julos.SetAgent(FakeJulos.Heim, Packages, 500, """{"error":"update_check_failed"}""");
        await Follower().TickAsync(default);
        Assert.Equal(["running -"], await States());

        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"security":0,"packages":[]}""");
        await Follower().TickAsync(default);
        Assert.Equal(["done ok"], await States());
        Assert.Equal(["True"], await _kit.ColumnAsync("select restart from system_updates"));
        // the restart step is done, the restart of the machine itself is still an open line
        var after = StepTimelineView.FromJson((await Get(Detail + "/steps")).Body);
        Assert.Equal("done", after.Steps[3].State);
        Assert.Equal(("A restart is still needed. You restart the machine yourself.", "wait"), (after.Steps[3].Lines![1].Text, after.Steps[3].Lines![1].State));
        // the machine names no package any more: the page of the run keeps its table, its contents and its size from the run's own notes
        var later = await Page(Detail);
        foreach (var words in new[] { "openssl", "What is in it", "3 of 3 packages", "id=\"pakete\"" }) Assert.Contains(words, later);
        Assert.DoesNotContain("No updates are open", later);
    }

    [Fact]
    public async Task A_job_the_agent_no_longer_knows_is_unknown_and_not_done()
    {
        await Confirm();
        await Follower().TickAsync(default);
        Assert.Equal(["running -"], await States());                    // it may still be on its way
        await Follower(TimeSpan.FromMinutes(3)).TickAsync(default);
        Assert.Equal(["unknown lost"], await States());
    }

    [Theory]
    [InlineData("failed", """{"error":"dpkg_failed","needsRepair":true}""", "unknown", "checking")]
    [InlineData("failed", """{"error":"apt_failed"}""", "failed", "failed")]
    [InlineData("interrupted", """{"error":"interrupted"}""", "unknown", "interrupted")]
    public void A_job_that_did_not_end_well_is_never_done(string state, string result, string ends, string code)
    {
        var run = new SystemRun(Guid.CreateVersion7(), "a", "p", Guid.CreateVersion7(), DateTimeOffset.UtcNow, null, [], 0, 3, RunStates.Running, null, false);
        var jobs = AgentMap.Jobs(System.Text.Json.JsonDocument.Parse(FakeJulos.JobsJson(run.Job, state, 1, 3, result)).RootElement);
        var judged = SystemRunRules.Judge(run, HostReading<AgentJob>.Of(jobs), run.StartedAt.AddMinutes(1));
        Assert.Equal((RunStep.End, ends, code), (judged.Step, judged.State, judged.Code));
    }

    [Fact]
    public async Task Old_lists_nothing_waiting_and_half_set_up_packages_refuse()
    {
        foreach (var (json, words) in new[]
        {
            (FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"listsAgeSeconds\":999999"), "lists are old"),
            ("""{"manager":"apt","count":0,"packages":[]}""", "No packages wait"),
            (FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"broken\":[\"openssl\"]"), "half set up"),
        })
        {
            var token = await FormToken();
            _julos.SetAgent(FakeJulos.Heim, Packages, 200, json);
            Settled();
            var answer = await Post(Question, _token, token, ("confirm", "1"));
            Assert.Contains(words, await answer.Content.ReadAsStringAsync());
        }
        Assert.Empty(await States());
        Assert.Equal(0, Ordered(Install));
    }

    [Fact]
    public async Task With_removals_nothing_is_ordered_and_the_pages_say_it()
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"removals\":2"));
        var token = await FormToken();
        var question = await Page(Question);
        Assert.Contains("Apt would remove 2 packages", question);
        Assert.DoesNotContain("name=\"shown\"", question);
        var detail = await Page(Detail);
        Assert.Contains("Apt would remove 2 packages", detail);
        Assert.DoesNotContain("href=\"" + Question, detail);
        await Post(Question, _token, token, ("confirm", "1"));
        Assert.Equal(0, Ordered(Install));
        Assert.Empty(await States());
    }

    [Fact]
    public async Task A_kernel_that_is_a_security_update_announces_the_restart_and_no_question_promises_there_is_none()
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"to\":\"6.12.6-1\",\"security\":false", "\"to\":\"6.12.6-1\",\"security\":true"));
        var question = await Page(Question);
        Assert.Contains("will need a restart", question);
        Assert.Contains("2 of them close a security hole", question);
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("linux-image-amd64", "less"));
        await Post("/updates", _token, await FormToken(), ("search", "1"));
        var without = await Page(Question);
        Assert.Contains("may need a restart", without);
        Assert.DoesNotContain("No restart", without);
    }

    // the real case of 23 December: all went in but a new kernel, and docker's restart kept Rechner from reading the end for half an hour
    [Fact]
    public async Task After_a_good_install_a_held_back_kernel_is_said_plainly_and_is_no_open_update()
    {
        await Confirm();
        var job = Assert.Single(await JobIds());
        await _kit.ColumnAsync("update system_updates set started_at = now() - interval '30 minutes' returning id::text");
        var ended = DateTimeOffset.UtcNow.AddMinutes(-28).ToUnixTimeSeconds();
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "done", 3, 3, """{"ok":true,"rebootRequired":true}""").Replace("\"action\"", "\"finishedAt\":" + ended + ",\"action\""));
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":2,"packages":[{"name":"linux-image-amd64","from":"6.12.5-1","to":"6.12.6-1","security":true},{"name":"linux-image-6.12.6-amd64","from":null,"to":"6.12.6-1","security":true,"new":true}],"keptBack":["linux-image-amd64"]}""");
        await Follower().TickAsync(default);
        Assert.Equal(["done ok"], await States());
        Assert.Equal([ended.ToString(System.Globalization.CultureInfo.InvariantCulture)], await _kit.ColumnAsync("select extract(epoch from ended_at)::bigint from system_updates"));
        var list = await Page("/updates");
        Assert.Contains("only a new kernel waits", list);
        Assert.DoesNotContain("Not possible", list);
        Assert.DoesNotContain("1 security", list);
        var page = await Page(Detail);
        Assert.Contains("done", page);
        Assert.DoesNotContain("waiting</span>", page);
    }

    [Theory]
    [InlineData(-5, true)]
    [InlineData(5, false)]                                                       // after now: not believed
    [InlineData(-90, false)]                                                     // before the start: not believed
    public void The_agents_own_time_of_the_end_counts_when_it_can_be_true(int minutes, bool believed)
    {
        var now = new DateTimeOffset(2026, 12, 23, 13, 47, 0, TimeSpan.Zero);
        var run = new SystemRun(Guid.CreateVersion7(), "a", "", Guid.Empty, now.AddMinutes(-30), null, [], 0, 1, RunStates.Running, null, false);
        Assert.Equal(believed ? now.AddMinutes(minutes) : now, SystemRunRules.Ended(run, now.AddMinutes(minutes), now));
    }

    [Fact]
    public async Task What_the_run_holds_back_is_named_and_not_counted_and_brings_no_restart()
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":3,"packages":[{"name":"curl","from":"8.14.1-2","to":"8.14.1-3"},{"name":"linux-image-amd64","from":"6.12.5-1","to":"6.12.6-1","security":true},{"name":"linux-image-6.12.6-amd64","from":null,"to":"6.12.6-1","security":true,"new":true}],"keptBack":["linux-image-amd64"]}""");
        var question = await Page(Question);
        Assert.Contains("1 package on Server", question);
        Assert.Contains("2 stay back: linux-image-amd64, linux-image-6.12.6-amd64", question);
        Assert.Contains("may need a restart", question);
        await Confirm();
        Assert.Equal(["1"], await _kit.ColumnAsync("select total from system_updates"));
        Assert.DoesNotContain("linux-image", Assert.Single(await _kit.ColumnAsync("select packages::text from system_updates")));
    }

    [Theory]
    [InlineData("\"proxmox\":false", true)]
    [InlineData("\"proxmox\":true", false)]                                    // dist-upgrade takes it
    [InlineData("\"proxmox\":true,\"held\":[\"curl\"]", true)]
    public void Only_what_the_run_itself_holds_counts_as_kept(string flags, bool kept)
    {
        var body = System.Text.Json.JsonDocument.Parse("{\"packages\":[{\"name\":\"curl\",\"from\":\"1\",\"to\":\"2\"}],\"keptBack\":[\"curl\"]," + flags + "}").RootElement;
        var host = AgentMap.Updates(new AgentMap.DoorHost("a", "a box", null, null), HostState.On, null, body);
        Assert.Equal(kept, host.Packages[0].Kept);
        Assert.Equal(kept ? "all_kept" : null, SystemRunRules.Why(host));
    }

    [Theory]
    [InlineData(999_000_000L, null, 0, false, "space")]
    [InlineData(1_000_000_000L, null, 0, false, null)]
    [InlineData(2_000_000_000L, null, 1_100_000, false, "space")]                       // twice the download
    [InlineData(null, null, 1_100_000, true, null)]                                     // nothing known, nothing refused
    [InlineData(5_000_000_000L, 149_000_000L, 0, true, "space_boot")]
    [InlineData(5_000_000_000L, 149_000_000L, 0, false, null)]                          // no kernel goes in
    public void Too_little_free_space_refuses_only_where_it_is_known(long? root, long? boot, int sizeKb, bool kernel, string? why)
    {
        var package = new PackageUpdate("p", "1", "2", PackageKind.Normal, sizeKb, "", kernel);
        Assert.Equal(why, SystemRunRules.Why(new HostUpdates("a", "a box", HostState.On, CopyKind.Unknown, 1, 0, kernel, [package], RootFree: root, BootFree: boot)));
    }

    [Fact]
    public async Task A_full_disk_of_the_reading_refuses_the_start_and_the_page_says_it()
    {
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson.Replace("\"freeBytes\":300000000000", "\"freeBytes\":500000000"));
        var token = await FormToken();
        Assert.Contains("Too little space is free on /", await Page(Question));
        Assert.Contains("Too little space is free on /", await Page(Detail));
        await Post(Question, _token, token, ("confirm", "1"));
        Assert.Equal(0, Ordered(Install));
    }

    [Fact]
    public async Task While_the_outcome_is_unknown_there_is_no_second_press_until_ten_quiet_minutes()
    {
        var asked = await Asked();
        await Send(asked);
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "interrupted", 1, 3, """{"error":"interrupted"}"""));
        await Follower().TickAsync(default);
        Assert.Equal(["unknown interrupted"], await States());
        Assert.Contains("may still run", await Page(Detail));
        Assert.DoesNotContain("href=\"" + Question, await Page(Detail));
        Assert.DoesNotContain("name=\"shown\"", await Page(Question));
        await Send(asked);
        Assert.Equal(1, Ordered(Install));
        await Follower().TickAsync(default);
        await Follower(TimeSpan.FromMinutes(11)).TickAsync(default);
        Assert.Contains("href=\"" + Question, await Page(Detail));
        await Send(asked);
        Assert.Equal(2, Ordered(Install));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("helper_closed")]
    public void An_agent_that_gave_up_waiting_does_not_know_the_outcome(string error)
    {
        var run = new SystemRun(Guid.CreateVersion7(), "a", "p", Guid.CreateVersion7(), DateTimeOffset.UtcNow, null, [], 0, 3, RunStates.Running, null, false);
        var jobs = AgentMap.Jobs(System.Text.Json.JsonDocument.Parse(FakeJulos.JobsJson(run.Job, "failed", 1, 3, "{\"error\":\"" + error + "\"}")).RootElement);
        Assert.Equal(RunStates.Unknown, SystemRunRules.Judge(run, HostReading<AgentJob>.Of(jobs), run.StartedAt.AddMinutes(1)).State);
    }

    [Fact]
    public async Task A_locked_package_system_has_its_own_words_and_no_press_right_away()
    {
        await Confirm();
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "failed", 0, 3, """{"error":"apt_locked","needsRepair":true}"""));
        await Follower().TickAsync(default);
        Assert.Equal(["failed apt_locked"], await States());
        var page = await Page(Detail);
        Assert.Contains("Another package program is running, nothing was changed", page);
        Assert.DoesNotContain("href=\"" + Question, page);
    }

    [Fact]
    public async Task Half_set_up_packages_are_repaired_once_after_a_question()
    {
        const string Repair = "/v1/host/updates/repair", Page_ = Detail + "/repair";
        _julos.SetAgent(FakeJulos.Heim, Repair, 200, """{"ok":true}""");
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"broken":["docker-ce","openssl"]}""");
        Settled("docker-ce", "openssl");
        var token = await FormToken();
        Assert.Contains("href=\"" + Page_, await Page(Detail));
        var question = await Page(Page_);
        foreach (var words in new[] { "docker-ce, openssl", "apt may fetch packages, or remove", "away for some minutes", "without automatic start stays off" }) Assert.Contains(words, question);
        await Post(Page_, _token, token);
        Assert.Equal(0, Ordered(Repair));
        var viewer = await _kit.AddPersonAsync("Viewer", "viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(Page_, viewer.Token, await FormToken(viewer.Token), ("confirm", "1"))).StatusCode);
        await Post(Page_, _token, token, ("confirm", "1"));
        var job = Assert.Single(_julos.Orders, o => o.Path == Repair).Body.GetProperty("job").GetString()!;
        Assert.Equal([job], await JobIds());
        var again = await Post(Page_, _token, token, ("confirm", "1"));
        Assert.Contains("running already", await again.Content.ReadAsStringAsync());
        Assert.Equal(1, Ordered(Repair));
        Assert.Contains("Set the packages up to the end", await Page(Detail));

        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "done", 0, 0, """{"ok":true,"rebootRequired":false}"""));
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"broken":[],"brokenKnown":true}""");
        await Follower().TickAsync(default);
        Assert.Equal(["done ok"], await States());
        await Post("/updates", _token, await FormToken(), ("search", "1"));          // the app's own reading is older than the follower's
        Assert.Contains("repaired and read again", await Page(Detail));
        Assert.DoesNotContain("href=\"" + Page_, await Page(Detail));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task After_a_finished_run_old_libraries_are_named_only_when_a_restart_is_needed(string reboot, bool said)
    {
        await Confirm();
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "done", 3, 3, "{\"ok\":true,\"rebootRequired\":" + reboot + "}"));
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"brokenKnown":true}""");
        await Follower().TickAsync(default);
        Assert.Equal(said, (await Page(Detail)).Contains("may use old libraries"));
    }

    [Fact]
    public async Task An_interrupted_run_that_got_through_becomes_done_and_else_stays_unknown_never_failed()
    {
        await Confirm();
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "interrupted", 1, 3, """{"error":"interrupted"}"""));
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson);
        await Follower().TickAsync(default);
        Assert.Equal(["unknown interrupted"], await States());
        await Follower().TickAsync(default);                            // everything still waits: not provable
        Assert.Equal(["unknown interrupted"], await States());
        foreach (var page in new[] { await Page("/updates"), await Page(Detail) })
        {
            Assert.Contains("utcome unknown", page);
            Assert.DoesNotContain("data-state=\"failed\"", page);
            Assert.DoesNotContain("1 of 3", page);
        }
        Assert.Equal("ready", StepTimelineView.FromJson((await Get(Detail + "/steps")).Body).State);

        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"broken":["openssl"]}""");
        await Follower().TickAsync(default);
        Assert.Equal(["unknown interrupted"], await States());
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"brokenKnown":true}""");
        await Follower().TickAsync(default);
        Assert.Equal(["done ok"], await States());
        Assert.Equal(["3"], await _kit.ColumnAsync("select done from system_updates"));
    }

    [Theory]
    [InlineData("""{"brokenKnown":true,"packages":[]}""", true)]
    [InlineData("""{"packages":[]}""", false)]                                                   // an agent that cannot audit
    [InlineData("""{"brokenKnown":true,"packages":[{"name":"curl","from":"2","to":"3"}]}""", true)]                   // at the run's version, a newer one waits
    [InlineData("""{"brokenKnown":true,"packages":[{"name":"curl","from":"1","to":"2"}]}""", false)]
    [InlineData("""{"packages":[],"broken":["curl"]}""", false)]
    [InlineData("""{"packages":[],"listsAgeSeconds":999999}""", false)]
    [InlineData("""{"packages":[],"truncated":true}""", false)]
    public void Only_a_reading_that_shows_it_proves_a_run(string body, bool proven)
    {
        var run = new SystemRun(Guid.CreateVersion7(), "a", "p", Guid.CreateVersion7(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [new RunPackage("curl", "1", "2")], 0, 1, RunStates.Unknown, "interrupted", false);
        var host = AgentMap.Updates(new AgentMap.DoorHost("a", "a box", null, null), HostState.On, null, System.Text.Json.JsonDocument.Parse(body).RootElement);
        Assert.Equal(proven, SystemRunRules.Proven(run, host));
    }

    // a run that was cut off while apt went on: what still waits, as the reading shows it then
    async Task<(string, string)[]> CutOff()
    {
        NoProcessList();
        var asked = await Asked();
        await Send(asked);
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "interrupted", 1, 3, """{"error":"interrupted"}"""));
        await Follower().TickAsync(default);
        return asked;
    }

    [Fact]
    public async Task No_order_is_taken_while_the_readings_of_an_unknown_run_still_move()
    {
        var asked = await CutOff();
        await Follower().TickAsync(default);                                     // everything waits
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"name\":\"openssl\",\"from\":\"3.5.1-1\",\"to\":\"3.5.1-1+deb13u1\"", "\"name\":\"wget\",\"from\":\"1\",\"to\":\"2\""));
        await Follower(TimeSpan.FromMinutes(11)).TickAsync(default);             // long after, but apt moved
        Assert.DoesNotContain("href=\"" + Question, await Page(Detail));
        await Send(asked);
        Assert.Equal(1, Ordered(Install));
        await Follower(TimeSpan.FromMinutes(22)).TickAsync(default);             // nothing moved since
        Assert.Equal(["True"], await _kit.ColumnAsync("select over from system_updates"));
    }

    [Fact]
    public async Task No_repair_is_said_or_offered_before_the_machine_was_quiet_with_a_bad_audit()
    {
        const string Page_ = Detail + "/repair", Repair = "/v1/host/updates/repair";
        _julos.SetAgent(FakeJulos.Heim, Repair, 200, """{"ok":true}""");
        NoProcessList();
        await Confirm();
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "failed", 0, 3, """{"error":"dpkg_broken","needsRepair":true}"""));
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"broken\":[\"openssl\"]"));
        await Follower().TickAsync(default);
        Assert.Equal(["unknown checking"], await States());
        await Post("/updates", _token, await FormToken(), ("search", "1"));
        var token = await FormToken();
        Assert.DoesNotContain("href=\"" + Page_, await Page(Detail));
        await Post(Page_, _token, token, ("confirm", "1"));
        Assert.Equal(0, Ordered(Repair));
        await Follower().TickAsync(default);
        await Follower(TimeSpan.FromMinutes(11)).TickAsync(default);
        Assert.Equal(["failed repair"], await States());
        Assert.Contains("href=\"" + Page_, await Page(Detail));
        await Post(Page_, _token, token, ("confirm", "1"));
        Assert.Equal(1, Ordered(Repair));
    }

    [Fact]
    public async Task A_repair_verdict_that_a_later_reading_disproves_goes_away()
    {
        await Confirm();
        await _kit.ColumnAsync("update system_updates set state = 'failed', code = 'repair', over = true, ended_at = now() returning id::text");
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"brokenKnown\":true"));       // clean, the run's packages still wait
        await Follower().TickAsync(default);
        Assert.Equal(["failed failed"], await States());
        await _kit.ColumnAsync("update system_updates set code = 'repair' returning id::text");
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"brokenKnown":true}""");
        await Follower().TickAsync(default);
        Assert.Equal(["done ok"], await States());
    }

    [Fact]
    public async Task Half_set_up_without_a_run_is_offered_a_repair_only_after_the_quiet_time()
    {
        const string Page_ = Detail + "/repair";
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"broken":["openssl"]}""");
        var list = await Page("/updates");
        Assert.Contains("being checked", list);
        Assert.DoesNotContain("Up to date: Server", list);
        Assert.DoesNotContain("href=\"" + Page_, await Page(Detail));
        Settled("openssl");
        Assert.Contains("href=\"" + Page_, await Page(Detail));
    }

    // as if the machine had been seen half set up this way for long
    void Settled(params string[] names)
    {
        var watch = _kit.App.Services.GetRequiredService<BrokenWatch>();
        var host = new HostUpdates(FakeJulos.Heim, "Server", HostState.On, CopyKind.Unknown, 0, 0, false, [], Broken: true, BrokenNames: names);
        watch.Apply(host with { Broken = false }, null, DateTimeOffset.UtcNow);
        watch.Apply(host, null, DateTimeOffset.UtcNow - TimeSpan.FromMinutes(11));
    }

    [Theory]
    [InlineData(",\"proxmox\":true", true)]
    [InlineData(",\"proxmox\":false", false)]
    [InlineData("", false)]
    public async Task A_host_of_other_machines_says_before_the_press_that_they_all_go_off_with_it(string machine, bool warned)
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3" + machine));
        foreach (var html in new[] { await Page(Question), await Page(Detail) })
            Assert.Equal(warned, html.Contains("Other machines run on this one"));
    }

    [Theory]
    [InlineData(",\"proxmox\":false", true)]
    [InlineData(",\"proxmox\":true", false)]
    [InlineData("", false)]                                                      // Rechner cannot tell which way the agent takes
    public async Task Removals_refuse_only_where_the_run_could_remove(string machine, bool allowed)
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"removals\":2,\"keptBack\":[\"curl\"]" + machine));
        var token = await FormToken();
        var question = await Page(Question);
        if (!allowed)
        {
            Assert.Contains("Apt would remove 2 packages", question);
            await Post(Question, _token, token, ("confirm", "1"));
            Assert.Equal(0, Ordered(Install));
            return;
        }
        Assert.DoesNotContain("would remove", question);
        Assert.Contains("1 stays back: curl", question);
        await Confirm();
        Assert.Equal(1, Ordered(Install));
        Assert.DoesNotContain("curl", Assert.Single(await _kit.ColumnAsync("select packages::text from system_updates")));
    }

    void NoProcessList() => _julos.SetAgent(FakeJulos.Heim, Processes, 404, """{"error":"unbekannt"}""");

    void Running(string name, string cmd, bool cut = false) => _julos.SetAgent(FakeJulos.Heim, Processes, 200,
        System.Text.Json.JsonSerializer.Serialize(new { processes = new[] { new { pid = 7, ppid = 1, name, user = "root", state = "S", cpu = 0.0, rss = 1, threads = 1, start = 1700000000, nice = 0, cmd } }, truncated = cut }));

    [Theory]
    [InlineData("apt-get", "apt-get upgrade -y", false, ProgramSight.Running)]
    [InlineData("dpkg", "/usr/bin/dpkg --configure -a", true, ProgramSight.Running)]
    [InlineData("sh", "/bin/sh /var/lib/dpkg/info/openssl.postinst configure", false, ProgramSight.Running)]
    [InlineData("unattended-upgr", "/usr/bin/python3 /usr/bin/unattended-upgrade", false, ProgramSight.Running)]
    [InlineData("unattended-upgr", "/usr/bin/python3 /usr/share/unattended-upgrades/unattended-upgrade-shutdown --wait-for-signal", false, ProgramSight.None)]
    [InlineData("sshd", "sshd", false, ProgramSight.None)]
    [InlineData("sshd", "sshd", true, ProgramSight.Unknown)]
    public void The_process_list_tells_whether_a_package_program_runs(string name, string cmd, bool cut, ProgramSight sight)
    {
        var p = new ProcessInfo(7, 1, 1, name, "root", ProcState.Sleep, new(OriginKind.System, ""), 0, 0, 0, 0, 1, null, 0, 0, cmd, []);
        Assert.Equal(sight, PackagePrograms.See(HostReading<ProcessInfo>.Of([p], !cut)));
        Assert.Equal(ProgramSight.Unknown, PackagePrograms.See(HostReading<ProcessInfo>.Failed(HostProblem.TooOld)));
    }

    [Fact]
    public async Task While_apt_is_in_the_process_list_the_clock_ends_nothing_and_two_looks_without_it_do()
    {
        var asked = await CutOff();
        Running("apt-get", "apt-get upgrade -y");
        await Follower(TimeSpan.FromMinutes(11)).TickAsync(default);
        await Follower(TimeSpan.FromMinutes(22)).TickAsync(default);
        Assert.Equal(["False"], await _kit.ColumnAsync("select over from system_updates"));
        await Send(asked);
        Assert.Equal(1, Ordered(Install));
        Running("sshd", "sshd");
        await Follower(TimeSpan.FromMinutes(23)).TickAsync(default);
        Assert.Equal(["False"], await _kit.ColumnAsync("select over from system_updates"));      // one look is not enough
        await Follower(TimeSpan.FromMinutes(23) + TimeSpan.FromSeconds(16)).TickAsync(default);
        Assert.Equal(["True"], await _kit.ColumnAsync("select over from system_updates"));
    }

    [Fact]
    public async Task An_offer_that_was_open_is_refused_when_apt_is_there_at_the_press()
    {
        var asked = await CutOff();
        await Follower(TimeSpan.FromMinutes(11)).TickAsync(default);
        await Follower(TimeSpan.FromMinutes(22)).TickAsync(default);
        Running("dpkg", "dpkg --unpack x.deb");
        var answer = await Send(asked);
        Assert.Contains("may still run", await answer.Content.ReadAsStringAsync());
        Assert.Equal(1, Ordered(Install));
    }

    [Fact]
    public async Task A_page_after_an_open_end_without_a_process_list_says_that_it_cannot_see()
    {
        await CutOff();
        Assert.Contains("cannot be seen", await Page(Detail));
    }

    [Fact]
    public async Task With_nothing_waiting_and_a_bad_audit_a_finished_run_is_not_done_and_without_an_audit_the_page_says_so()
    {
        await Confirm();
        var job = Assert.Single(await JobIds());
        _julos.SetAgent(FakeJulos.Heim, Jobs, 200, FakeJulos.JobsJson(job, "done", 3, 3, """{"ok":true}"""));
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[],"broken":["openssl"],"brokenKnown":true}""");
        await Follower().TickAsync(default);
        Assert.Equal(["unknown checking"], await States());
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, """{"manager":"apt","count":0,"packages":[]}""");
        await Follower(TimeSpan.FromSeconds(1)).TickAsync(default);
        await Follower(TimeSpan.FromSeconds(30)).TickAsync(default);
        Assert.Equal(["failed repair"], await States());                   // the job's word stands: this agent cannot take it back
        await _kit.ColumnAsync("update system_updates set state = 'done', code = 'ok' returning id::text");
        await Post("/updates", _token, await FormToken(), ("search", "1"));
        Assert.Contains("cannot say whether something was left half set up", await Page(Detail));
    }

    static ProcessInfo Proc(int pid, int parent, string name, string cmd, ProcState state = ProcState.Sleep, int? minutes = null) =>
        new(pid, parent, 0, name, "root", state, new(OriginKind.System, ""), 0, 0, 0, 0, 1, minutes, 0, 0, cmd, []);

    static PackageProgram? Found(params ProcessInfo[] rows) => PackagePrograms.Find(HostReading<ProcessInfo>.Of([Proc(1, 0, "systemd", "/sbin/init"), .. rows], true));

    [Theory]
    [InlineData("less", "less /var/log/apt/term.log")]
    [InlineData("grep", "grep dpkg /var/log/syslog")]
    [InlineData("vim", "vim /usr/bin/apt")]
    [InlineData("man", "man apt")]
    [InlineData("sh", "sh -c sleep 60 && apt update")]
    [InlineData("bash", "bash -c apt-get")]
    [InlineData("apt.systemd.dai", "/bin/sh /usr/lib/apt/apt.systemd.daily install")]
    [InlineData("sleep", "sleep 1234")]
    [InlineData("apt-get", "apt-get -s -q -o Debug::NoLocking=true dist-upgrade")]
    [InlineData("apt", "apt list --upgradable")]
    [InlineData("dpkg", "dpkg -l")]
    [InlineData("dpkg", "/usr/bin/dpkg --print-architecture")]
    public void A_word_on_a_command_line_and_a_look_that_takes_no_lock_are_not_a_package_program(string name, string cmd) =>
        Assert.Null(Found(Proc(50, 1, name, cmd)));

    [Theory]
    [InlineData("apt-get", "apt-get -y upgrade", "apt-get")]
    [InlineData("apt", "apt upgrade", "apt")]
    [InlineData("dpkg", "dpkg --configure -a", "dpkg")]
    [InlineData("x.postinst", "/bin/sh -e /var/lib/dpkg/info/x.postinst configure", "script")]
    [InlineData("unattended-upgr", "/usr/bin/python3 /usr/bin/unattended-upgrade", "unattended-upgrade")]
    public void The_machines_own_package_programs_are_named_from_the_list_only(string name, string cmd, string seen) =>
        Assert.Equal(new PackageProgram(seen, 12), Found(Proc(50, 1, name, cmd, minutes: 12)));

    [Fact]
    public void A_dead_entry_and_a_thread_of_the_kernel_lock_nothing()
    {
        Assert.Null(Found(Proc(50, 1, "dpkg", "dpkg --configure -a", ProcState.Zombie)));
        Assert.Null(Found(Proc(2, 0, "kthreadd", "kthreadd"), Proc(60, 2, "apt", "apt")));
    }

    [Theory]
    [InlineData("containerd-shim")]
    [InlineData("conmon")]
    [InlineData("lxc-start")]
    [InlineData("lxc-attach")]
    [InlineData("systemd-nspawn")]
    public void A_containers_own_apt_does_not_lock_the_machine(string runner)
    {
        ProcessInfo[] container = [Proc(40, 1, runner, runner), Proc(41, 40, "cron", "cron -f"), Proc(42, 41, "apt-get", "apt-get upgrade"), Proc(43, 42, "dpkg", "dpkg --unpack x.deb")];
        Assert.Null(Found(container));
        Assert.Equal("apt-get", Found([.. container, Proc(50, 1, "apt-get", "apt-get upgrade")])!.Name);
        // a way out of the container: what it starts may be the machine's own
        Assert.NotNull(Found(Proc(40, 1, runner, runner), Proc(41, 40, "nsenter", "nsenter -t 1 -m apt-get upgrade"), Proc(42, 41, "apt-get", "apt-get upgrade")));
    }

    [Fact]
    public async Task A_lock_by_the_process_list_says_which_program_and_since_when_and_shows_no_command_line()
    {
        var asked = await CutOff();
        await Follower(TimeSpan.FromMinutes(11)).TickAsync(default);
        await Follower(TimeSpan.FromMinutes(22)).TickAsync(default);
        var start = DateTimeOffset.UtcNow.AddMinutes(-12).ToUnixTimeSeconds();
        _julos.SetAgent(FakeJulos.Heim, Processes, 200, "{\"processes\":[{\"pid\":7,\"ppid\":1,\"name\":\"dpkg\",\"user\":\"root\",\"state\":\"S\",\"start\":" + start + ",\"cmd\":\"dpkg --unpack secret-thing.deb\"}],\"truncated\":false}");
        await _kit.ColumnAsync("update system_updates set ended_at = ended_at returning id::text");
        await Post("/updates", _token, await FormToken(), ("search", "1"));
        foreach (var page in new[] { await Page(Detail), await Page(Question) })
        {
            Assert.Contains("Still running on the machine: dpkg (for 12 min)", page);
            Assert.DoesNotContain("secret-thing", page);
        }
        await Send(asked);
        Assert.Equal(1, Ordered(Install));
    }

    [Fact]
    public async Task Another_persons_machine_or_a_made_up_id_can_neither_be_refreshed_nor_installed()
    {
        var second = await _kit.AddPersonAsync("Second Person", "admin");
        _person.ByUser[second.Id] = "person-sub-0002";
        _julos.HostsOf["person-sub-0002"] = """{"hosts":[{"id":"00000000-0000-7000-8000-0000000000b9","name":"Theirs","agent":null}]}""";
        var token = await FormToken(second.Token);
        const string Made = "00000000-0000-7000-8000-00000000ffff";
        foreach (var (url, who) in new[] { (Question, second.Token), ("/updates/system:" + Made + "/install", _token) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Get(url, who)).Status);
            var post = await Post(url, who, who == _token ? await FormToken() : token, ("confirm", "1"));
            Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        }
        var source = _kit.App.Services.GetRequiredService<IHostSource>();
        foreach (var (person, host) in new[] { ("person-sub-0002", FakeJulos.Heim), (FakeJulos.Sub, Made) })
        {
            Assert.Equal(OrderResult.Refused, await source.InstallAll(person, host, new string('a', 32), default));
            Assert.Equal(OrderResult.Refused, await source.RefreshLists(person, host, default));
        }
        Assert.Empty(_julos.Orders);
        Assert.Empty(await States());
    }

    [Fact]
    public async Task Without_the_right_to_update_there_is_no_button_and_a_post_is_refused()
    {
        var viewer = await _kit.AddPersonAsync("Viewer", "viewer");
        Assert.DoesNotContain("href=\"" + Question, await Page(Detail, viewer.Token));
        Assert.Contains("href=\"" + Question, await Page(Detail));
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Question, viewer.Token)).Status);
        var token = await FormToken(viewer.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(Question, viewer.Token, token, ("confirm", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/updates", viewer.Token, token, ("id", Row))).StatusCode);
        Assert.Empty(_julos.Orders);
    }

    [Fact]
    public async Task Update_all_leaves_the_system_packages_out()
    {
        await Post("/updates", _token, await FormToken(), ("all", "1"));
        Assert.NotEmpty(_julos.Started);
        Assert.DoesNotContain(_julos.Started, id => id.StartsWith("system:", StringComparison.Ordinal));
        Assert.Equal(0, Ordered(Install));
    }

    [Theory]
    [InlineData(",\"listsAgeSeconds\":90000", 1)]
    [InlineData(",\"listsAgeSeconds\":null", 1)]
    [InlineData(",\"listsAgeSeconds\":3600", 0)]
    [InlineData("", 0)]
    public async Task The_refresher_asks_only_for_lists_older_than_a_day(string age, int orders)
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3" + age));
        await _kit.App.Services.GetRequiredService<ListRefresher>().TickAsync(default);
        Assert.Equal(orders, Ordered(Refresh));
    }

    [Fact]
    public async Task A_machine_that_does_not_allow_it_is_not_asked_again_and_the_page_says_so()
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"listsAgeSeconds\":90000"));
        _julos.SetAgent(FakeJulos.Heim, Refresh, 403, """{"error":"not_permitted","need":"updates"}""");
        var refresher = _kit.App.Services.GetRequiredService<ListRefresher>();
        await refresher.TickAsync(default);
        await refresher.TickAsync(default);
        Assert.Equal(1, Ordered(Refresh));
        Assert.True(refresher.Denied(FakeJulos.Heim));
        Assert.Contains("does not allow Machines to refresh", await Page("/updates"));
        Assert.Contains("does not allow Machines to refresh", await Page(Detail));
    }

    [Fact]
    public async Task Check_for_updates_reads_the_lists_again_however_fresh_and_needs_the_permission()
    {
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"listsAgeSeconds\":60"));
        var answer = await Post("/updates", _token, await FormToken(), ("search", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, answer.StatusCode);
        Assert.Contains(FakeJulos.Heim, _julos.Orders.Where(o => o.Path == Refresh).Select(o => o.Host));
        var asked = Ordered(Refresh);
        var viewer = await _kit.AddPersonAsync("Viewer", "viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/updates", viewer.Token, await FormToken(viewer.Token), ("search", "1"))).StatusCode);
        Assert.Equal(asked, Ordered(Refresh));
    }

    [Fact]
    public async Task The_refresher_leaves_a_machine_alone_while_an_install_runs()
    {
        await Confirm();
        _julos.SetAgent(FakeJulos.Heim, Packages, 200, FakeJulos.UpdatesJson.Replace("\"count\":3", "\"count\":3,\"listsAgeSeconds\":90000"));
        await _kit.App.Services.GetRequiredService<ListRefresher>().TickAsync(default);
        Assert.Equal(0, Ordered(Refresh));
    }

    [Fact]
    public async Task The_badge_shows_the_number_of_waiting_rows_amber_with_a_security_fix()
    {
        var page = await Page("/updates");
        Assert.Equal(5, Regex.Matches(page, "<li class=\"ur-row").Count);
        Assert.Matches("class=\"nav-badge count nv-amber\"[^>]*>(<[^>]+>)*5<", page);
    }
}
