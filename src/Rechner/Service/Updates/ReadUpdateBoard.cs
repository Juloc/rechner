using Base.Core;
using Base.Service;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>Everything the updates page shows: every waiting update grouped by machine, and the machines with none. The machines and their packages from the host source, apps, agents and JulOS from the update source; the running ones with their job.</summary>
[NoTool("the updates page's list; no tool in V1")]
public sealed class ReadUpdateBoard(IHostSource hosts, IUpdateSource updates, IHubPerson people, UpdatesTicker ticker) : Service<None, UpdateBoard>
{
    private const int MaxJobs = 20;

    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override async ValueTask<Result<UpdateBoard>> Run(Call<None> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = await hosts.Hosts(person);
        if (read.Problem != HostProblem.None) return new UpdateBoard(new([], null, read.Problem), UpdateProblem.None, null, [], []);
        var packages = await hosts.Updates(person);
        var list = await updates.List(person, c.Ct);
        var jobs = await Jobs(person, list.Items, c.Ct);
        var (groups, quiet) = BoardRules.Group(read.Rows, packages, list.Items, jobs);
        if (list.Items.Any(i => i.State == UpdateStates.Running)) ticker.Watch(c.Caller.UserId);
        return new UpdateBoard(new(read.Rows, null), list.Problem, list.CheckedAt, groups, quiet);
    }

    // only what runs or did not work needs its job (the step, the reason)
    private async Task<Dictionary<string, UpdateJob>> Jobs(string? person, IReadOnlyList<UpdateItem> items, CancellationToken ct)
    {
        var wanted = items.Where(i => i.JobId is not null && i.State is UpdateStates.Running or UpdateStates.PutBack or UpdateStates.Failed).Take(MaxJobs).ToList();
        var read = await Task.WhenAll(wanted.Select(i => updates.Job(person, i.JobId!.Value, ct).AsTask()));
        return wanted.Zip(read).Where(x => x.Second is not null).ToDictionary(x => x.First.Id, x => x.Second!, StringComparer.Ordinal);
    }
}
