using System.Net;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;
using Rechner.Updates;

namespace Rechner.Tests;

/// <summary>Every press of the updates pages shows its job in its own key: the state of each row's key, what the answer of a post says, the key of "Update all", the parts a press exchanges and the pages without script.</summary>
public sealed class UpdatesKeysTests : IAsyncLifetime
{
    FakeJulos _julos = null!;
    AppKit _kit = null!;
    string _token = "";

    const string Agent = "agent:" + FakeJulos.Heim;

    public async ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        var link = new FakeLink(_julos) { Scopes = [HubDoor.Hosts, HubDoor.Agent, HubDoor.Updates] };
        _kit = await AppKit.StartAsync(background: false, services =>
        {
            services.AddSingleton(new FakeAllowed(false));
            services.AddSingleton<IHubLink>(link);
            services.AddSingleton<IHubPerson>(new FakePerson());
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

    async Task<HttpResponseMessage> Post(string url, params (string Name, string Value)[] fields)
    {
        var found = Regex.Match(await Page("/updates"), "name=\"" + RequestChecks.TokenField + "\" value=\"([^\"]+)\"");
        Assert.True(found.Success, "no form on the page");
        var request = _kit.Get(url, _token);
        request.Method = HttpMethod.Post;
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        request.Content = new FormUrlEncodedContent(fields.Append((RequestChecks.TokenField, found.Groups[1].Value)).Select(f => KeyValuePair.Create(f.Item1, f.Item2)));
        return await _kit.Client.SendAsync(request);
    }

    // the key where a phone has it (decision 1091): the main action in the top bar, every other one a line of the "⋮"; else the key in the page itself
    static string Key(string html, string id) => Regex.Match(html, "<b-jobkey[^>]* id=\"" + Regex.Escape(id) + "(-top-acts|-lines)?\".*?</b-jobkey>", RegexOptions.Singleline).Value;
    static string State(string html, string id) => Regex.Match(Key(html, id), "data-state=\"([a-z]+)\"").Groups[1].Value;

    // the app Todo of the made-up list in another state, with the job of the door
    static string Todo(string state) => FakeJulos.DefaultUpdates.Replace("\"state\":\"ready\",\"startable\":true},\n  {\"id\":\"app:notes\"", "\"state\":\"" + state + "\",\"startable\":true,\"jobId\":\"" + FakeJulos.JobId + "\"},\n  {\"id\":\"app:notes\"");

    [Theory]
    [InlineData("ready", "ready")]
    [InlineData("running", "running")]
    [InlineData("done", "done")]
    [InlineData("put_back", "failed")]
    [InlineData("failed", "failed")]
    public async Task A_row_carries_its_key_in_every_state(string source, string key)
    {
        _julos.UpdatesList = Todo(source);
        var html = await Page("/updates");
        Assert.Equal(key, State(html, "go-app:todo"));
        Assert.Contains("jk-round", Key(html, "go-app:todo"));          // a round key on a phone
        Assert.Contains("has-do", html);
        Assert.Equal("locked", State(html, "go-julos"));
        Assert.DoesNotContain("name=\"id\" value=\"julos\"", html);      // a locked key sends nothing
    }

    [Fact]
    public async Task The_answer_of_a_press_shows_the_update_running_and_brings_the_region_with_its_stream()
    {
        var before = await Page("/updates");
        Assert.DoesNotContain("/api/live/updates", Regex.Match(before, "<b-region[^>]*>").Value);          // nothing runs: the region follows nothing
        // the made-up door goes on saying "ready" for a moment after the order
        Assert.Equal(HttpStatusCode.SeeOther, (await Post("/updates", ("id", "app:todo"))).StatusCode);
        var html = await Page("/updates");
        Assert.Equal("running", State(html, "go-app:todo"));
        Assert.Contains("data-parts=\"upd-board\"", Key(html, "go-app:todo"));
        Assert.Contains("data-swap=\"upd-board\"", html);
        Assert.Contains("/api/live/updates", Regex.Match(html, "<b-region[^>]*>").Value);
        Assert.Equal("running", State(await Page("/updates/live"), "go-app:todo"));
        await Post("/updates", ("id", "app:todo"));
        Assert.Equal(["app:todo"], _julos.Started);
    }

    [Fact]
    public async Task The_key_of_update_all_says_how_far_what_it_started_is()
    {
        Assert.Equal("ready", State(await Page("/updates"), "upd-all"));
        await Post("/updates", ("all", "1"));
        var running = await Page("/updates/keys");
        Assert.Equal("running", State(running, "upd-all"));
        Assert.Contains("<span class=\"jk-of\" hidden>", Key(running, "upd-all"));      // one job: no "x of y"
        Assert.Contains("data-source=\"/updates/keys\"", Key(await Page("/updates"), "upd-all"));
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"size\":48210,\"state\":\"ready\"", "\"size\":48210,\"state\":\"done\",\"jobId\":\"" + FakeJulos.JobId + "\"");
        Assert.Equal("done", State(await Page("/updates/keys"), "upd-all"));
    }

    [Fact]
    public async Task The_keys_of_the_list_stand_in_the_bar_each_place_with_an_id_of_its_own()
    {
        var html = await Page("/updates");
        Assert.Contains("id=\"upd-all-top-acts\" data-job=\"upd-all\"", html);
        Assert.Contains("id=\"upd-search-lines\" data-job=\"upd-search\"", html);
        var ids = Regex.Matches(html, "<b-jobkey[^>]* id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.DoesNotContain("data-swap=\"upd-head\"", html);
    }

    [Fact]
    public async Task The_rows_post_in_place_and_a_system_one_asks_first()
    {
        var html = await Page("/updates");
        Assert.Contains("<b-swap data-parts=\"upd-board\">", html);
        var system = Key(html, "go-system:" + FakeJulos.Heim);
        Assert.Contains("href=\"/updates/system:" + FakeJulos.Heim + "/install\"", system);
        Assert.Contains("data-dialog", system);
        var detail = Key(await Page("/updates/system:" + FakeJulos.Heim), "det-go");
        Assert.Contains("data-dialog", detail);
    }

    [Fact]
    public async Task Check_for_updates_is_ready_again_at_once()
    {
        for (var i = 0; i < 2; i++)
        {
            var answer = await Post("/updates", ("search", "1"));
            Assert.Equal("/updates", answer.Headers.Location!.OriginalString);
            Assert.Equal("ready", State(await Page("/updates"), "upd-search"));
        }
    }

    [Fact]
    public async Task The_page_of_one_update_has_its_keys_in_the_bar_also_while_it_runs()
    {
        var page = await Page("/updates/app:todo");
        Assert.Equal("ready", State(page, "det-go"));
        Assert.Equal("ready", State(page, "det-skip"));
        await Post("/updates/app:todo");
        Assert.Equal("running", State(await Page("/updates/app:todo"), "det-go"));
        Assert.Equal("locked", State(await Page("/updates/app:todo"), "det-skip"));
        Assert.Equal("running", State(await Page("/updates/detail-keys?id=app%3Atodo"), "det-go"));
    }

    static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    static UpdateItem Item(string id, string state) => new(id, UpdateStates.Agent, "h", "Server", "JulOS agent", "1", "2", false, false, null, state, true, null);

    static UpdateBoard Board(UpdateBatch? batch, params UpdateItem[] items) =>
        new(new([], null), UpdateProblem.None, null, [new BoardGroup("Server", null, [.. items.Select(i => BoardRules.Row(i))])], []) { Batch = batch };

    static JobKeyState? All(UpdateBatch? batch, params UpdateItem[] items) => BoardRules.AllState(Board(batch, items), Now);

    static UpdateBatch Both(DateTimeOffset? ended = null) => new(new HashSet<string> { "agent:a", "agent:b" }, 0, ended);

    [Fact]
    public void Update_all_is_ready_running_done_or_failed_by_what_it_started()
    {
        Assert.Equal("ready", All(null, Item("agent:a", UpdateStates.Ready))!.Name);
        Assert.Null(All(null, Item("agent:a", UpdateStates.Done)));
        var half = All(Both(), Item("agent:a", UpdateStates.Done), Item("agent:b", UpdateStates.Running))!;
        Assert.Equal(("running", 50, 1, 2), (half.Name, half.Percent!.Value, half.Step, half.Of));
        Assert.Equal("done", All(Both(Now), Item("agent:a", UpdateStates.Done), Item("agent:b", UpdateStates.Done))!.Name);
        Assert.Equal("back", All(Both(Now), Item("agent:a", UpdateStates.Done), Item("agent:b", UpdateStates.PutBack))!.Name);
        Assert.Equal("failed", All(new UpdateBatch(new HashSet<string>(), 1), Item("agent:a", UpdateStates.Ready))!.Name);
    }

    [Fact]
    public void Done_stands_for_half_a_minute_after_the_last_one_ended_and_then_there_is_no_key()
    {
        var items = new[] { Item("agent:a", UpdateStates.Done), Item("agent:b", UpdateStates.Done) };
        Assert.Equal("done", All(Both(Now.AddSeconds(-29)), items)!.Name);
        Assert.Null(All(Both(Now.AddSeconds(-31)), items));
        Assert.Null(All(Both(Now.AddSeconds(-31)), Item("agent:a", UpdateStates.Done), Item("agent:b", UpdateStates.PutBack) with { Startable = false }));
        // the job's own time of the end counts before the time the app saw it
        static BoardRow Ended(string id, DateTimeOffset at) =>
            BoardRules.Row(Item(id, UpdateStates.Done), new UpdateJob(Guid.NewGuid(), id, [new JobStep("check", UpdateStates.Done, [], null, null, null, null, at)], UpdateStates.Done, null, 1));
        static UpdateBoard At(DateTimeOffset last) => new(new([], null), UpdateProblem.None, null, [new BoardGroup("Server", null, [Ended("agent:a", last.AddMinutes(-5)), Ended("agent:b", last)])], []) { Batch = Both(Now) };
        Assert.Equal("done", BoardRules.AllState(At(Now.AddSeconds(-20)), Now)!.Name);
        Assert.Null(BoardRules.AllState(At(Now.AddMinutes(-2)), Now));
    }

    [Fact]
    public void The_end_of_an_update_all_is_the_first_time_none_of_it_runs()
    {
        var time = new Clock();
        var started = new StartedUpdates(time);
        started.All("p", ["agent:a"], 0);
        Assert.Null(started.Batch("p", _ => true)!.Ended);
        time.Now += TimeSpan.FromSeconds(40);
        var seen = time.Now;
        Assert.Equal(seen, started.Batch("p", _ => false)!.Ended);
        time.Now += TimeSpan.FromSeconds(40);
        Assert.Equal(seen, started.Batch("p", _ => false)!.Ended);
    }

    [Fact]
    public void A_just_started_update_reads_as_running_until_its_source_says_so()
    {
        var time = new Clock();
        var started = new StartedUpdates(time);
        var job = Guid.NewGuid();
        UpdateListing Listing(string state, Guid? jobId = null) => new([new("app:x", UpdateStates.App, null, "JulOS", "X", "1", "2", false, false, null, state, true, jobId)], null);
        started.Note("p", "app:x", job);
        Assert.Equal((UpdateStates.Running, (Guid?)job), (started.Over("p", Listing(UpdateStates.Ready)).Items[0].State, started.Over("p", Listing(UpdateStates.Ready)).Items[0].JobId));
        Assert.Equal(UpdateStates.Ready, started.Over("somebody else", Listing(UpdateStates.Ready)).Items[0].State);
        Assert.Equal(UpdateStates.PutBack, started.Over("p", Listing(UpdateStates.PutBack, job)).Items[0].State);
        Assert.Equal(UpdateStates.Ready, started.Over("p", Listing(UpdateStates.Ready)).Items[0].State);          // the source has spoken
        started.Note("p", "app:x", job);
        time.Now += StartedUpdates.Keep + TimeSpan.FromSeconds(1);
        Assert.Equal(UpdateStates.Ready, started.Over("p", Listing(UpdateStates.Ready)).Items[0].State);
    }

    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
