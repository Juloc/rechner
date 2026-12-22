using Base.Core;
using Base.Service;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// One update by its id, only one of the person's own list: an app, the agents of a machine or JulOS (with its job), or the system packages of one of their machines (with the packages that match the filter and the search).
/// An id that is not in the list is not found, the same as one that does not exist.
/// </summary>
[NoTool("the updates page's detail; no tool in V1")]
public sealed class ReadUpdate(IHostSource hosts, IUpdateSource updates, IHubPerson people, UpdatesTicker ticker) : Service<UpdateDetailQuery, UpdateDetail>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override Error? Validate(UpdateDetailQuery input)
    {
        var v = new Validator();
        v.OptionalText("q", input.Search, 100);
        v.OptionalText("id", input.Id, 100);
        return v.Error;
    }

    protected override async ValueTask<Result<UpdateDetail>> Run(Call<UpdateDetailQuery> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        if (c.In.Id.StartsWith("system:", StringComparison.Ordinal)) return await SystemPackages(person, c.In);
        var list = await updates.List(person, c.Ct);
        if (list.Problem != UpdateProblem.None) return new UpdateDetail(null, list.Problem);
        if (list.Items.FirstOrDefault(i => i.Id == c.In.Id) is not { } item) return Error.NotFound();
        // the last job is shown only while it is what the item says: a ready item waits for a new version
        var job = item.JobId is { } id && item.State != UpdateStates.Ready ? await updates.Job(person, id, c.Ct) : null;
        if (item.State == UpdateStates.Running) ticker.Watch(c.Caller.UserId);
        return new UpdateDetail(BoardRules.Row(item, job), UpdateProblem.None);
    }

    private async ValueTask<Result<UpdateDetail>> SystemPackages(string? person, UpdateDetailQuery q)
    {
        var read = await hosts.Hosts(person);
        if (read.Problem != HostProblem.None) return new UpdateDetail(null, UpdateProblem.None, read.Problem);
        var id = q.Id["system:".Length..];
        if ((await hosts.Updates(person)).FirstOrDefault(h => h.HostId == id) is not { } host) return Error.NotFound();
        var filtered = UpdateRules.Filtered([host], UpdateRules.FilterKey(q.Filter), (q.Search ?? "").Trim())[0];
        return new UpdateDetail(BoardRules.SystemRow(host), UpdateProblem.None, host.Problem, filtered, UpdateRules.Count([host]));
    }
}
