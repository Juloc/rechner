using Base.Core;
using Base.Service;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>Everything the updates page shows: every waiting update grouped by machine, and the machines with none. The machines and their packages from the host source, apps, agents and JulOS from the update source; the running ones with their job.</summary>
[NoTool("the updates page's list; no tool in V1")]
public sealed class ReadUpdateBoard(IHostSource hosts, IUpdateSource updates, IHubPerson people, UpdatesTicker ticker, ListRefresher refresher, WaitingCounts counts, BrokenWatch watch, IHubLink link, StartedUpdates started, TimeProvider time) : Service<None, UpdateBoard>
{
    private const int MaxJobs = 20;

    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override async ValueTask<Result<UpdateBoard>> Run(Call<None> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = await hosts.UpdateHosts(person);
        if (read.Problem != HostProblem.None) return new UpdateBoard(new([], null, read.Problem), UpdateProblem.None, null, [], [], Restarting: await RestartLog.RunsFor(c.Sql, c.Caller.UserId, c.Ct));
        var packages = await hosts.Updates(person);
        var list = await updates.List(person, c.Ct);
        var jobs = await Jobs(person, list.Items, c.Ct);
        string[] ids = [.. read.Rows.Select(h => h.Id)];
        var batch = c.Sql.Batch();      // the installs, the person's skips and what was installed in one trip (PERF-02)
        var latest = SystemUpdates.Latest(batch, ids);
        var own = Skips.Of(batch, c.Caller.UserId);
        var done = SystemUpdates.Done(batch, ids, BoardRules.MaxHistory);
        var restarted = RestartLog.Latest(batch, ids);
        await batch.RunAsync(c.Ct);
        IReadOnlyDictionary<string, SystemRun> runs = latest.Items.ToDictionary(r => r.HostId, StringComparer.Ordinal);
        packages = [.. packages.Select(p => watch.Apply(p, runs.GetValueOrDefault(p.HostId), time.GetUtcNow()))];
        // no word of a repair while a package program is in the process list
        for (var i = 0; i < packages.Count; i++)
            if (packages[i].Broken && await PackagePrograms.See(hosts, person, packages[i].HostId) == ProgramSight.Running)
                packages = [.. packages.Select((p, n) => n == i ? p with { Unsettled = true } : p)];
        var denied = ids.Where(refresher.Denied).ToHashSet(StringComparer.Ordinal);
        var (groups, quiet) = BoardRules.Group(read.Rows, packages, list.Items, jobs, runs, denied, time.GetUtcNow());
        var (shown, skipped) = SkipRules.Apply(groups, SkipRules.Merge(own.Items, list.Skipped));
        var history = BoardRules.History(list.Items, jobs, done.Items, read.Rows, time.GetUtcNow());
        var restarts = await RestartRows(person, read.Rows, restarted.Items.ToDictionary(r => r.HostId, StringComparer.Ordinal), runs, c.Ct);
        var restarting = restarts.Any(r => r.Stage == RestartStage.Running);
        if (restarting || list.Items.Any(i => i.State == UpdateStates.Running) || runs.Values.Any(r => r.State == RunStates.Running)) ticker.Watch(c.Caller.UserId);
        var board = new UpdateBoard(new(read.Rows, null), list.Problem, list.CheckedAt, shown, SkipRules.Left(quiet, groups, shown, skipped, read.Rows), history, skipped, restarts, restarting)
            { Store = list.Problem == UpdateProblem.NoRight && (await link.Open(c.Ct))?.Site is { } site ? site + "/store" : null, Batch = started.Batch(person, ids => shown.Any(g => g.Rows.Any(r => r.State == UpdateStates.Running && ids.Contains(r.Id)))) };
        var waiting = board.Rows.Where(r => r.Open).ToList();
        counts.Set(person, waiting.Count, waiting.Any(r => r.Security), skipped.Count(r => r.State == UpdateStates.Ready));
        return board;
    }

    // the restart row of each machine that has one: asked of the machines that answer, and of those with a restart of the last hour
    private async Task<IReadOnlyList<RestartRow>> RestartRows(string? person, IReadOnlyList<HostSummary> machines, IReadOnlyDictionary<string, RestartRun> last, IReadOnlyDictionary<string, SystemRun> installs, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var asked = machines.Where(h => h.Problem == HostProblem.None || last.GetValueOrDefault(h.Id) is { } r && (r.State == RestartStates.Running || now - r.EndedAt < RestartRules.ShowDoneFor)).ToList();
        var readings = await Task.WhenAll(asked.Select(h => hosts.ReadRestart(person, h.Id, ct).AsTask()));
        var rows = new List<RestartRow>();
        for (var i = 0; i < asked.Count; i++)
        {
            if (RestartRules.Row(asked[i], readings[i], last.GetValueOrDefault(asked[i].Id), now) is not { } row) continue;
            // no restart is offered in the middle of an install
            if (row.Stage == RestartStage.Need && installs.GetValueOrDefault(asked[i].Id) is { State: RunStates.Running }) continue;
            rows.Add(row);
        }
        return rows;
    }

    // what runs or did not work needs its job (the step, the reason), a finished one for the time it ended
    private async Task<Dictionary<string, UpdateJob>> Jobs(string? person, IReadOnlyList<UpdateItem> items, CancellationToken ct)
    {
        var wanted = items.Where(i => i.JobId is not null && i.State is UpdateStates.Running or UpdateStates.PutBack or UpdateStates.Failed or UpdateStates.Done)
            .OrderBy(i => i.State == UpdateStates.Done ? 1 : 0).Take(MaxJobs).ToList();
        var read = await Task.WhenAll(wanted.Select(i => updates.Job(person, i.JobId!.Value, ct).AsTask()));
        return wanted.Zip(read).Where(x => x.Second is not null).ToDictionary(x => x.First.Id, x => x.Second!, StringComparer.Ordinal);
    }
}
