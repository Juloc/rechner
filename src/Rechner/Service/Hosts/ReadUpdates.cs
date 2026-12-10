using Base.Core;
using Base.Service;

namespace Rechner.Hosts;

/// <summary>The open updates of all machines in one list, filtered by kind and searched by package name.</summary>
[NoTool("the updates page's list; no tool in V1")]
public sealed class ReadUpdates(IHostSource source, IHubPerson people) : Service<UpdateQuery, UpdateList>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override Error? Validate(UpdateQuery input)
    {
        var v = new Validator();
        v.OptionalText("q", input.Search, 100);
        return v.Error;
    }

    protected override async ValueTask<Result<UpdateList>> Run(Call<UpdateQuery> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = await source.Hosts(person);
        if (read.Problem != HostProblem.None) return new UpdateList(new([], null, read.Problem), [], UpdateRules.Count([]));
        var hosts = read.Rows;
        var all = await source.Updates(person);
        return new UpdateList(new(hosts, null), UpdateRules.Filtered(all, UpdateRules.FilterKey(c.In.Filter), (c.In.Search ?? "").Trim()), UpdateRules.Count(all));
    }
}
