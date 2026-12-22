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
        Assert.Equal(["agent:a", "system:a"], groups[1].Rows.Select(r => r.Id));
        var system = groups[1].Rows[1];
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
    public void All_starts_every_startable_ready_one_with_JulOS_last()
    {
        var order = BoardRules.StartOrder([Item("julos", "julos"), Item("app:x", "app"), Item("app:y", "app", "running"), Item("app:z", "app", startable: false), Item("agent:a", "agent", machine: "a")]);
        Assert.Equal(["app:x", "agent:a", "julos"], order.Select(i => i.Id));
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
        var todo = (await fake.Start(null, "app:todo")).JobId!.Value;
        var notes = (await fake.Start(null, FakeUpdates.PutBackId)).JobId!.Value;
        Assert.Equal("running", (await fake.Start(null, "app:todo")).Refusal);
        Assert.Equal("not_yet", (await fake.Start(null, "julos")).Refusal);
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
        Assert.Equal("done", items.Single(i => i.Id == "app:todo").State);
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
        var row = BoardRules.SystemRow(new HostUpdates("heim", "Heimserver", HostState.On, CopyKind.Unknown, 0, 0, false, [], ListsCheckedAt: at), Run(RunStates.Done, 2), at);
        Assert.Equal((UpdateStates.Done, true, 2), (row.State, row.Security, row.Packages));
    }
}
