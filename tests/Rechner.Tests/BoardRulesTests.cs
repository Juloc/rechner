using Base.Ui;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner.Tests;

/// <summary>The rules of the updates page, pure: grouping, what may start, what the head says, and the made-up updates.</summary>
public sealed class BoardRulesTests
{
    sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    static UpdateItem Item(string id, string kind, string state = "ready", bool startable = true, string? machine = null) =>
        new(id, kind, machine, machine ?? "JulOS", id, "1", "2", false, false, null, state, startable, null);

    static HostSummary Host(string id, HostState state = HostState.On) => new(id, id + " box", state, "Debian 13", "", 1, 1, 0, 1, 1, 0, 0, 0, 0, false, [], []);

    static UpdateBoard Board(UpdateProblem source, params UpdateItem[] items)
    {
        var (groups, quiet) = BoardRules.Group([Host("a")], [], items);
        return new UpdateBoard(new([], null), source, null, groups, quiet);
    }

    [Fact]
    public void Apps_and_JulOS_are_one_group_and_a_machine_holds_its_agents_and_packages()
    {
        var packages = new HostUpdates("a", "a box", HostState.On, CopyKind.Btrfs, 1, 1, true, [new("openssl", "1", "2", PackageKind.Security, 2, "")]);
        var (groups, quiet) = BoardRules.Group([Host("a"), Host("b"), Host("c", HostState.Down)], [packages],
            [Item("julos", "julos"), Item("app:x", "app"), Item("agent:a", "agent", machine: "a")]);
        Assert.Equal(2, groups.Count);
        Assert.Null(groups[0].Machine);
        Assert.Equal(["julos", "app:x"], groups[0].Rows.Select(r => r.Id));
        Assert.Equal("a box", groups[1].Machine);
        Assert.Equal(["system:a", "agent:a"], groups[1].Rows.Select(r => r.Id));
        var system = groups[1].Rows[0];
        Assert.Equal((1, true, true, 2048L), (system.Packages, system.Security, system.Restart, system.SizeBytes));
        Assert.True(BoardRules.CanStart(system));
        Assert.Equal(["b box", "c box"], quiet.Select(q => q.Name));
        Assert.True(quiet[1].Off);
    }

    [Fact]
    public void A_machine_with_old_package_lists_is_never_up_to_date()
    {
        static HostUpdates Lists(string json) => AgentMap.Updates(new AgentMap.DoorHost("a", "a box", null, null), HostState.On, null, System.Text.Json.JsonDocument.Parse(json).RootElement);
        Assert.True(Lists("""{"packages":[],"listsAgeSeconds":172801,"listsCheckedAt":1767600000}""").ListsOld);
        Assert.True(Lists("""{"packages":[],"listsAgeSeconds":null,"listsCheckedAt":null}""").ListsOld);
        Assert.False(Lists("""{"packages":[],"listsAgeSeconds":3600,"listsCheckedAt":1767600000}""").ListsOld);
        Assert.False(Lists("""{"packages":[]}""").ListsOld);                       // an agent that tells nothing
        var (groups, quiet) = BoardRules.Group([Host("a")], [Lists("""{"packages":[],"listsAgeSeconds":999999,"listsCheckedAt":1767600000}""")], []);
        Assert.True(Assert.Single(quiet).ListsOld);
        Assert.Null(BoardRules.HeroOf(new UpdateBoard(new([], null), UpdateProblem.None, null, groups, quiet)));
    }

    [Fact]
    public void Apps_and_JulOS_stand_first_on_the_one_machine_that_runs_docker_and_on_their_own_when_that_is_not_clear()
    {
        var packages = new HostUpdates("a", "a box", HostState.On, CopyKind.Btrfs, 1, 0, false, [new("tar", "1", "2", PackageKind.Normal, 2, "")]);
        UpdateItem[] items = [Item("app:x", "app"), Item("agent:a", "agent", machine: "a"), Item("julos", "julos")];
        var (groups, quiet) = BoardRules.Group([Host("a") with { Docker = true }, Host("b")], [packages], items);
        var only = Assert.Single(groups);
        Assert.Equal(("a box", true), (only.Machine, only.Docker));
        Assert.Equal(["julos", "app:x", "system:a", "agent:a"], only.Rows.Select(r => r.Id));
        Assert.Equal("b box", Assert.Single(quiet).Name);
        foreach (var hosts in new[] { new[] { Host("a"), Host("b") }, [Host("a") with { Docker = true }, Host("b") with { Docker = true }] })
        {
            var (apart, _) = BoardRules.Group(hosts, [packages], items);
            Assert.Null(apart[0].Machine);
            Assert.Equal(["julos", "app:x"], apart[0].Rows.Select(r => r.Id));
        }
    }

    [Theory]
    [InlineData("julos", "julos")]
    [InlineData("app:todo", "to-do")]
    [InlineData("app:docker", "docker")]
    [InlineData("app:docker-app", "docker")]
    [InlineData("app:school-notes", "school")]
    [InlineData("app:finance", "finance")]
    [InlineData("app:Jularr", "jularr")]
    [InlineData("app:mail", "mail")]
    [InlineData("app:calendar", "calendar")]
    [InlineData("app:nas", "nas")]
    [InlineData("app:something", null)]
    [InlineData("agent:heim", null)]
    [InlineData("system:heim", null)]
    public void The_picture_of_an_update_follows_its_id(string id, string? picture) => Assert.Equal(picture, BoardRules.PictureId(id));

    [Theory]
    [InlineData("Debian 13", "Debian")]
    [InlineData("Debian GNU/Linux 13 (trixie)", "Debian")]
    [InlineData("Microsoft Windows 11 Pro", "Windows")]
    [InlineData("Windows 11", "Windows")]
    [InlineData("13", "")]
    [InlineData("", "")]
    public void The_system_row_is_named_by_the_family_of_the_machine(string os, string name) => Assert.Equal(name, BoardRules.OsName(os));

    [Fact]
    public void Never_up_to_date_with_old_lists_no_answer_or_a_problem()
    {
        Assert.True(BoardRules.IsCurrent(new QuietMachine("a", HostProblem.None)));
        Assert.False(BoardRules.IsCurrent(new QuietMachine("a", HostProblem.None, ListsOld: true)));
        Assert.False(BoardRules.IsCurrent(new QuietMachine("a", HostProblem.None, Off: true)));
        foreach (var problem in Enum.GetValues<HostProblem>().Where(p => p != HostProblem.None)) Assert.False(BoardRules.IsCurrent(new QuietMachine("a", problem)));
    }

    [Fact]
    public void What_is_over_for_a_day_is_history_and_no_row_and_only_five_are_kept()
    {
        var now = new DateTimeOffset(2026, 1, 9, 10, 0, 0, TimeSpan.Zero);
        static UpdateJob Ended(DateTimeOffset at) => new(Guid.NewGuid(), "x", [.. BoardRules.StepKeys.Select(k => new JobStep(k, "done", [], null, null, null, at, at))], "done", null, 1);
        UpdateItem[] items = [Item("app:old", "app", "done"), Item("app:new", "app", "done"), Item("app:back", "app", "put_back", startable: false), Item("app:again", "app", "put_back"), Item("app:unknown", "app", "done")];
        var jobs = new Dictionary<string, UpdateJob> { ["app:old"] = Ended(now.AddDays(-3)), ["app:new"] = Ended(now.AddHours(-1)), ["app:back"] = Ended(now.AddDays(-2)), ["app:again"] = Ended(now.AddDays(-2)) };
        var (groups, _) = BoardRules.Group([Host("a")], [], items, jobs, now: now);
        Assert.Equal(["app:new", "app:again", "app:unknown"], Assert.Single(groups).Rows.Select(r => r.Id));
        SystemRun[] runs = [.. Enumerable.Range(1, 4).Select(i => new SystemRun(Guid.NewGuid(), "a", "", Guid.NewGuid(), now.AddDays(-i), now.AddDays(-i).AddHours(5), [], 0, 0, "done", "ok", false))];
        var past = BoardRules.History(items, jobs, runs, [Host("a")], now);
        Assert.Equal(5, past.Count);
        Assert.DoesNotContain(past, p => p.Id == "app:new");      // still a row: not said twice
        Assert.Contains(past, p => p is { Id: "app:back", PutBack: true });
        Assert.Contains(past, p => p is { Kind: "system", Name: "Debian" });
    }

    [Fact]
    public void All_starts_the_ready_agents_and_no_app_for_now()
    {
        var order = BoardRules.StartOrder([Item("julos", "julos"), Item("app:x", "app"), Item("app:y", "app", "running"), Item("app:z", "app", startable: false), Item("agent:a", "agent", machine: "a"), Item("agent:b", "agent", "running", machine: "b")]);
        Assert.Equal(["agent:a"], order.Select(i => i.Id));
    }

    [Fact]
    public void The_head_never_claims_up_to_date_when_the_apps_cannot_be_read()
    {
        Assert.Null(BoardRules.HeroOf(Board(UpdateProblem.NoRight)));
        Assert.Equal(UpdateHeroState.Done, BoardRules.HeroOf(Board(UpdateProblem.None))!.Value.State);
        var ready = BoardRules.HeroOf(Board(UpdateProblem.None, Item("app:x", "app"), Item("app:y", "app", "put_back")))!.Value;
        Assert.Equal((UpdateHeroState.Ready, 1), (ready.State, ready.Count));
        var failed = BoardRules.HeroOf(Board(UpdateProblem.None, Item("app:y", "app", "put_back")))!.Value;
        Assert.Equal((UpdateHeroState.Failed, 1), (failed.State, failed.Count));
        var running = BoardRules.HeroOf(Board(UpdateProblem.None, Item("app:x", "app", "running"), Item("app:y", "app", "done")))!.Value;
        Assert.Equal((UpdateHeroState.Running, 1, 50), (running.State, running.Count, running.Percent));
    }

    [Fact]
    public async Task A_made_up_update_plays_the_five_steps_from_the_clock_and_one_is_put_back()
    {
        var clock = new Clock(new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero));
        var fake = new FakeUpdates(clock);
        var todo = (await fake.Start(null, "app:finance")).JobId!.Value;
        var notes = (await fake.Start(null, FakeUpdates.PutBackId)).JobId!.Value;
        Assert.Equal("running", (await fake.Start(null, "app:finance")).Refusal);
        Assert.Equal("not_yet", (await fake.Start(null, "app:mail")).Refusal);
        Assert.Equal("not_found", (await fake.Start(null, "app:none")).Refusal);
        clock.Now = clock.Now.AddSeconds(9);
        var job = (await fake.Job(null, todo))!;
        Assert.Equal(["done", "done", "running", "wait", "wait"], job.Steps.Select(s => s.State));
        Assert.Null(job.Outcome);
        Assert.Null(await fake.Job("another", todo));                            // a person's jobs are their own
        clock.Now = clock.Now.AddSeconds(12);
        Assert.Equal(("done", "ok"), ((await fake.Job(null, todo))!.Outcome, (await fake.Job(null, todo))!.Code));
        var back = (await fake.Job(null, notes))!;
        Assert.Equal("put_back", back.Outcome);
        Assert.Equal(["done", "done", "done", "failed", "wait"], back.Steps.Select(s => s.State));
        var items = (await fake.List(null)).Items;
        Assert.Equal("done", items.Single(i => i.Id == "app:finance").State);
        Assert.Equal("put_back", items.Single(i => i.Id == FakeUpdates.PutBackId).State);
    }

    [Fact]
    public void The_steps_of_an_install_have_the_count_from_the_start_and_the_security_tag_stays_to_the_end()
    {
        var at = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
        SystemRun Run(string state, int done) => new(Guid.NewGuid(), "heim", "", Guid.NewGuid(), at, state == RunStates.Running ? null : at, [new("openssl", "1", "2", true), new("tar", "1", "2")], done, 2, state, null, false);
        foreach (var (run, done) in new[] { (Run(RunStates.Running, 0), 0L), (Run(RunStates.Running, 1), 1L), (Run(RunStates.Done, 2), 2L) })
        {
            var step = BoardRules.JobOf(run, at).Steps[2];
            Assert.Equal((done, 2L), (step.Done!.Value, step.Total!.Value));
        }
        var row = BoardRules.SystemRow(new HostUpdates("heim", "Home server", HostState.On, CopyKind.Unknown, 0, 0, false, [], ListsCheckedAt: at), Run(RunStates.Done, 2), at);
        Assert.Equal((UpdateStates.Done, true, 2), (row.State, row.Security, row.Packages));
    }

    static UpdateBoard Of(IReadOnlyList<HostSummary> hosts, IReadOnlyList<UpdateItem> items, IReadOnlyList<BoardRow>? skipped = null)
    {
        var (groups, quiet) = BoardRules.Group(hosts, [], items);
        return new UpdateBoard(new(hosts, null), UpdateProblem.None, null, groups, quiet, Skipped: skipped);
    }

    [Fact]
    public void All_is_up_to_date_only_with_nothing_waiting_nothing_skipped_and_no_restart_needed()
    {
        Assert.Equal(UpdateHeroState.Done, BoardRules.HeroOf(Of([Host("a")], []))!.Value.State);
        var reboot = BoardRules.HeroOf(Of([Host("a") with { NeedsReboot = true }], []))!.Value;
        Assert.Equal((UpdateHeroState.Ready, 0, 1), (reboot.State, reboot.Count, reboot.Restart));
        var put = BoardRules.HeroOf(Of([Host("a")], [], [BoardRules.Row(Item("app:x", "app"))]))!.Value;
        Assert.Equal(UpdateHeroState.Ready, put.State);
    }

    [Fact]
    public void A_restart_counts_once_for_a_machine_as_long_as_it_needs_one()
    {
        var julos = Item("julos", "julos") with { Restart = true };
        Assert.Equal(1, BoardRules.Restarts(Of([Host("a")], [julos])));
        // the machine already needs one: its updates that bring a restart add none
        Assert.Equal(1, BoardRules.Restarts(Of([Host("a") with { Docker = true, NeedsReboot = true }], [julos])));
        Assert.Equal(1, BoardRules.Restarts(Of([Host("a") with { NeedsReboot = true }], [Item("app:x", "app", "done")])));
    }

    [Fact]
    public void A_machine_with_only_skipped_updates_stays_in_sight_with_their_number()
    {
        HostSummary[] hosts = [Host("a")];
        var (before, quiet) = BoardRules.Group(hosts, [], [Item("agent:a", "agent", machine: "a")]);
        var (after, skipped) = SkipRules.Apply(before, new Dictionary<string, string> { ["agent:a"] = "2" });
        var left = Assert.Single(SkipRules.Left(quiet, before, after, skipped, hosts));
        Assert.Equal(("a box", 1), (left.Name, left.Skipped));
    }

    [Theory]
    [InlineData("ready", null, 0)]
    [InlineData("running", "wait", 0)]
    [InlineData("running", "running", 0)]
    [InlineData("running", "done", 84)]
    public void The_download_keeps_its_meter_in_every_state(string state, string? step, long done)
    {
        var texts = new Words(Base.Ui.Texts.Load(["de", "en"], typeof(Base.Ui.Page).Assembly, typeof(BoardRules).Assembly)["de"]);
        var job = step is null ? null : new UpdateJob(Guid.NewGuid(), "x", [.. BoardRules.StepKeys.Select(k => new JobStep(k, k == "download" ? step : "wait", [], null, null, null, null, null))], null, null, 0);
        var row = BoardRules.Row(Item("app:x", "app", state), job) with { SizeBytes = 84_000_000 };
        var meter = BoardRules.Timeline(row, job, texts, DateTimeOffset.UtcNow).Steps[1].Meter!.Value;
        Assert.Equal((done, 84L), (meter.Done, meter.Total));
    }

    [Fact]
    public void Both_languages_have_the_same_keys()
    {
        static string[] Keys(string language) => [.. File.ReadAllLines(Path.Combine(Root(), "src", "Rechner", "Texts", language + ".txt"))
            .Where(l => !l.StartsWith('#') && l.Contains(" = ", StringComparison.Ordinal)).Select(l => l[..l.IndexOf(" = ", StringComparison.Ordinal)]).Order(StringComparer.Ordinal)];
        Assert.Equal(Keys("de"), Keys("en"));
    }

    static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Rechner", "Texts", "de.txt"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void The_page_of_a_machine_shows_the_runs_own_packages_while_it_runs_and_after_it_worked_with_nothing_new_waiting()
    {
        var now = new DateTimeOffset(2026, 1, 9, 10, 0, 0, TimeSpan.Zero);
        SystemRun Run(string state, DateTimeOffset? ended = null) => new(Guid.NewGuid(), "a", "", Guid.NewGuid(), now.AddMinutes(-5), ended, [new("openssl", "1", "2", true)], 1, 1, state, null, false);
        HostUpdates Waiting(params PackageUpdate[] packages) => new("a", "a box", HostState.On, CopyKind.Btrfs, packages.Length, 0, false, packages);
        var one = new PackageUpdate("tar", "1", "2", PackageKind.Normal, 2, "");
        Assert.NotNull(BoardRules.ShownRun(Run("running"), Waiting(one), now));
        Assert.NotNull(BoardRules.ShownRun(Run("done", now), Waiting(), now));
        Assert.NotNull(BoardRules.ShownRun(Run("done", now), Waiting(one with { Kept = true }), now));
        Assert.Null(BoardRules.ShownRun(Run("done", now), Waiting(one), now));
        Assert.Null(BoardRules.ShownRun(Run("done", now.AddDays(-2)), Waiting(), now));
        Assert.Null(BoardRules.ShownRun(Run("failed", now), Waiting(), now));
        Assert.Equal((PackageKind.Security, 0), (new RunPackage("x", "1", "2", true).AsPackage().Kind, new RunPackage("x", "1", "2", true).AsPackage().SizeKb));
    }

    [Fact]
    public void The_facts_keep_their_room_while_something_runs_and_for_an_hour_after()
    {
        var now = new DateTimeOffset(2026, 1, 9, 10, 0, 0, TimeSpan.Zero);
        UpdateBoard With(string state, DateTimeOffset? ended)
        {
            var job = new UpdateJob(Guid.NewGuid(), "x", [.. BoardRules.StepKeys.Select(k => new JobStep(k, "done", [], null, null, null, ended, ended))], null, null, 0);
            return new(new([], null), UpdateProblem.None, null, [new BoardGroup("a", null, [BoardRules.Row(Item("app:x", "app", state), job)])], []);
        }
        Assert.True(BoardRules.Lately(With("running", null), now));
        Assert.True(BoardRules.Lately(With("done", now.AddMinutes(-59)), now));
        Assert.False(BoardRules.Lately(With("done", now.AddMinutes(-61)), now));
    }
}
