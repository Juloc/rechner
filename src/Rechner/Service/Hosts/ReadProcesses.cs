using Base.Core;
using Base.Service;

namespace Rechner.Hosts;

/// <summary>The processes of one machine: the list or the tree, filtered, searched and in the asked order. The key of the order and of the filter are whitelisted here again (the page's words are not trusted).</summary>
[NoTool("the processes page's list; no tool in V1")]
public sealed class ReadProcesses(IHostSource source, IHubPerson people, ProcessOrders orders) : Service<ProcessQuery, ProcessList>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override Error? Validate(ProcessQuery input)
    {
        var v = new Validator();
        v.OptionalText("host", input.Host, 40);
        v.OptionalText("q", input.Search, 100);
        v.OptionalText("o", input.Order, 40);
        return v.Error;
    }

    protected override async ValueTask<Result<ProcessList>> Run(Call<ProcessQuery> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = c.In.Alone ? await source.HostsFor(person, c.In.Host ?? "") : await source.Hosts(person);
        if (read.Problem != HostProblem.None) return new ProcessList(new([], null, read.Problem), [], ProcessRules.Count([]), null, null);
        var hosts = read.Rows;
        // a panel in the address names its own machine (the table's panel address carries no ?host=)
        var panelAsked = c.In.Panel is { } asked && ProcessRef.TryParse(asked, out var index, out var panelPid) && index < hosts.Count ? (Index: index, Pid: panelPid) : default((int Index, int Pid)?);
        var host = panelAsked is { } p0 ? hosts[p0.Index] : MachineChoice.Pick(hosts, c.In.Host);
        if (host.Problem != HostProblem.None) return new ProcessList(new(hosts, host, host.Problem), [], ProcessRules.Count([]), null, null);
        if (c.In.Alone && c.In.Host is { Length: > 0 } wanted && host.Id != wanted) return new ProcessList(new(hosts, host), [], ProcessRules.Count([]), null, null);
        var reading = await source.Processes(person, host.Id);
        var all = reading.Rows;
        var filter = ProcessRules.FilterKey(c.In.Filter);
        var search = (c.In.Search ?? "").Trim();
        IReadOnlyList<ProcessInfo> rows = c.In.Tree ? ProcessRules.Tree(all, filter, search) : ProcessRules.Flat(all, filter, search, ProcessRules.SortKey(c.In.Sort), c.In.Descending);
        // a reading that failed has no rows: it must not take the view's places away
        if (reading.Problem == HostProblem.None) rows = orders.Keep(c.In.Order, c.Caller.UserId, rows, c.In.Tree || !reading.Complete ? null : all);
        var panel = panelAsked is { } p1 ? all.FirstOrDefault(p => p.Pid == p1.Pid) : null;
        var parent = panel is null ? null : all.FirstOrDefault(p => p.Pid == panel.ParentPid)?.Name;
        return new ProcessList(new(hosts, host, reading.Problem), rows, ProcessRules.Count(all), panel, parent);
    }
}

/// <summary>One process for its side panel, which the table fetches by the process's GUID (<see cref="ProcessRef"/>).</summary>
[NoTool("a panel of the processes page; no tool in V1")]
public sealed class ReadProcess(IHostSource source, IHubPerson people) : Service<Guid, ProcessDetail>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override async ValueTask<Result<ProcessDetail>> Run(Call<Guid> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var hosts = (await source.Hosts(person)).Rows;
        if (!ProcessRef.TryParse(c.In, out var index, out var pid) || index >= hosts.Count) return Error.NotFound();
        var all = (await source.Processes(person, hosts[index].Id)).Rows;
        var p = all.FirstOrDefault(x => x.Pid == pid);
        if (p is null) return Error.NotFound();
        return new ProcessDetail(hosts[index], p, all.FirstOrDefault(x => x.Pid == p.ParentPid)?.Name);
    }
}
