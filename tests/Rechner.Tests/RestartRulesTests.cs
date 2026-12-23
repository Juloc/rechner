using System.Text.Json;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner.Tests;

/// <summary>The rules of a restart: which machine is offered one, what a running one says from the agent's phase, and how it ends.</summary>
public sealed class RestartRulesTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    static HostSummary Machine(string os = "Debian 13") => new("heim", "Server", HostState.On, os, "6.12.5", 4, 8, 4, 100, 50, 1, 5, 0, 0, false, [], []);

    static RestartReading Reading => new(Needed: true, CanReboot: true, CanUpdate: true);

    static RestartRun Run(TimeSpan age, string? code = null) => new(Guid.Parse("00000000-0000-7000-8000-0000000000aa"), "heim", "sub", Guid.Empty, Now - age, null, RestartStates.Running, code);

    static HostReading<AgentJob> NoJobs => HostReading<AgentJob>.Of([]);

    [Fact]
    public void Only_a_machine_that_needs_it_and_allows_it_is_offered()
    {
        Assert.True(RestartRules.Offered(Machine(), Reading));
        Assert.True(RestartRules.Offered(Machine(), Reading with { Needed = false, KernelWaits = true }));
        Assert.False(RestartRules.Offered(Machine(), Reading with { Needed = false }));
        Assert.False(RestartRules.Offered(Machine(), Reading with { CanReboot = false }));
        Assert.False(RestartRules.Offered(Machine(), Reading with { Needed = false, KernelWaits = true, CanUpdate = false }));
        Assert.False(RestartRules.Offered(Machine(), Reading with { Blocked = "would_remove" }));
        Assert.False(RestartRules.Offered(Machine("Proxmox VE"), Reading));
        Assert.False(RestartRules.Offered(Machine(), new RestartReading(HostProblem.TooOld)));
        Assert.False(RestartRules.Offered(Machine(), Reading with { Phase = RestartPhases.Returning }));
    }

    [Fact]
    public void A_running_one_says_what_the_agent_says_and_a_silent_machine_is_starting()
    {
        var run = Run(TimeSpan.FromSeconds(30));
        string Word(RestartReading? r) => RestartRules.Live(run, r, Now).Word;
        Assert.Equal("upd.restart_w_kernel", Word(Reading with { Phase = RestartPhases.Installing, Job = run.Job }));
        Assert.Equal("upd.restart_w_down", Word(Reading with { Phase = RestartPhases.Restarting, Job = run.Job }));
        Assert.Equal("upd.restart_w_boot", Word(new RestartReading(HostProblem.Offline)));
        Assert.Equal("upd.restart_w_apps", Word(Reading with { Phase = RestartPhases.Returning, Job = run.Job }));
        Assert.Equal("upd.restart_w_one", RestartRules.Live(Run(TimeSpan.Zero, "repair"), Reading with { Phase = RestartPhases.Returning }, Now).Word);
    }

    [Fact]
    public void It_ends_only_by_the_agent_s_word_or_after_15_minutes_without_the_machine()
    {
        var run = Run(TimeSpan.FromMinutes(3));
        var off = new RestartReading(HostProblem.Offline);
        Assert.Equal((RestartStates.Done, "ok"), RestartRules.Judge(run, Reading with { Phase = RestartPhases.Done, Job = run.Job }, null, Now));
        Assert.Equal(RestartStates.Partial, RestartRules.Judge(run, Reading with { Phase = RestartPhases.Partial, Job = run.Job }, null, Now)!.Value.State);
        Assert.Equal((RestartStates.Failed, "no_restart"), RestartRules.Judge(run, Reading with { Phase = RestartPhases.Failed, Job = run.Job, Code = "no_restart" }, null, Now));
        // an unknown word, and the done of an older job, are never taken for done
        Assert.Null(RestartRules.Judge(run, Reading with { Phase = "unknown", Job = run.Job }, null, Now));
        Assert.Equal((RestartStates.Failed, "not_started"), RestartRules.Judge(run, Reading with { Phase = RestartPhases.Done, Job = "other" }, NoJobs, Now));
        Assert.Null(RestartRules.Judge(Run(TimeSpan.FromSeconds(20)), Reading with { Phase = RestartPhases.Done, Job = "other" }, NoJobs, Now));
        Assert.Equal((RestartStates.Failed, "failed"), RestartRules.Judge(run, Reading, HostReading<AgentJob>.Of([new(run.Job, "power.restart", "failed", null, null, null, null, false)]), Now));
        Assert.Null(RestartRules.Judge(Run(TimeSpan.FromMinutes(14)), off, null, Now));
        Assert.Equal((RestartStates.Failed, "away"), RestartRules.Judge(Run(TimeSpan.FromMinutes(16)), off, null, Now));
    }

    [Fact]
    public void The_row_of_an_ended_one_names_what_was_healed_or_is_missing()
    {
        var done = Run(TimeSpan.FromMinutes(5)) with { State = RestartStates.Done, Code = "ok", EndedAt = Now - TimeSpan.FromMinutes(2) };
        var told = new RestartReading(Phase: RestartPhases.Done, Fixed: [new("Caddy", "address")]);
        var row = RestartRules.Row(Machine(), told, done, Now)!;
        Assert.Equal((RestartStage.Done, "Caddy"), (row.Stage, row.Name));
        Assert.Null(RestartRules.Row(Machine(), told, done with { EndedAt = Now - TimeSpan.FromHours(2) }, Now));
        var partial = done with { State = RestartStates.Partial };
        var missing = RestartRules.Row(Machine(), new(Phase: RestartPhases.Partial, Missing: [new("a", "stops"), new("b", "gone")]), partial, Now)!;
        Assert.Equal((RestartStage.NotOk, 2), (missing.Stage, missing.Count));
    }

    [Fact]
    public void A_failed_upgrade_with_containers_down_can_be_fixed_and_without_says_why()
    {
        var run = Run(TimeSpan.FromMinutes(3));
        var down = Reading with { Phase = RestartPhases.Failed, Job = run.Job, Code = "apt_locked", Missing = [new("Caddy", "start_failed")] };
        Assert.Equal((RestartStates.Partial, "apt_locked"), RestartRules.Judge(run, down, null, Now));
        var ended = run with { State = RestartStates.Partial, Code = "apt_locked", EndedAt = Now };
        Assert.Equal((RestartStage.NotOk, true), Shown(down, ended, r => (r.Stage, r.Fixable)));
        Assert.False(Shown(down with { Missing = [new("Caddy", "not_permitted")] }, ended, r => r.Fixable));
        var failed = run with { State = RestartStates.Failed, Code = "too_many", EndedAt = Now };
        Assert.Equal((RestartStage.Failed, "upd.restart_why_too_many", true), Shown(Reading, failed, r => (r.Stage, r.Reason, r.Offered)));
        Assert.Null(Shown(Reading, failed with { Code = "something_new" }, r => r.Reason));
    }

    [Fact]
    public void A_done_one_that_was_not_checked_says_so()
    {
        var run = Run(TimeSpan.FromMinutes(3));
        Assert.Equal((RestartStates.Done, "not_checked"), RestartRules.Judge(run, Reading with { Phase = RestartPhases.Done, Job = run.Job, Code = "not_checked" }, null, Now));
        var ended = run with { State = RestartStates.Done, Code = "not_checked", EndedAt = Now };
        Assert.True(Shown(new RestartReading(HostProblem.Offline), ended, r => r.NotChecked));
    }

    static T Shown<T>(RestartReading reading, RestartRun run, Func<RestartRow, T> pick) => pick(RestartRules.Row(Machine(), reading, run, Now)!);

    [Fact]
    public void A_name_of_a_container_is_cut_to_60_characters()
    {
        using var body = JsonDocument.Parse("{\"phase\":\"partial\",\"missing\":[{\"name\":\"" + new string('x', 200) + "\",\"code\":\"stops\"}]}");
        using var health = JsonDocument.Parse("{\"allow\":[\"reboot\"]}");
        var reading = AgentMap.Restart(body.RootElement, health.RootElement);
        Assert.Equal(60, reading.Missing![0].Name.Length);
        Assert.True(reading is { CanReboot: true, CanUpdate: false });
    }

    [Theory]
    [InlineData("caddy-caddy-1", "caddy")]
    [InlineData("docker-app-docker-app-1", "docker-app")]
    [InlineData("paperless-db-1", "paperless-db")]
    [InlineData("app-2026", "app-2026")]
    [InlineData("Caddy", "Caddy")]
    [InlineData("1", "1")]
    [InlineData("", "")]
    public void A_container_is_named_as_a_person_knows_it(string name, string said) => Assert.Equal(said, RestartRules.Short(name));
}
