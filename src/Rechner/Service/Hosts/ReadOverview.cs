using Base.Core;
using Base.Service;
using Rechner.Hosts;

namespace Rechner.Hosts;

/// <summary>The numbers of the first page: every machine with its live minute, and what needs a look. From the source's memory, read only.</summary>
[NoTool("the first page's numbers; no tool in V1")]
public sealed class ReadOverview(IHostSource source, IHubPerson people, IHubLink link) : Service<None, OverviewData>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override async ValueTask<Result<OverviewData>> Run(Call<None> c) => await source.Overview(await people.Sub(c.Caller.UserId, c.Sql, c.Ct)) with { Site = (await link.Open(c.Ct))?.Site };
}

/// <summary>To look at the machines, and to start an update. For now only the administrator holds them (owner, 10 Dec): the administrator holds every permission (SEC-03).</summary>
public static class RechnerPermissions
{
    public const string Read = "rechner.read", Update = "rechner.update";
}
