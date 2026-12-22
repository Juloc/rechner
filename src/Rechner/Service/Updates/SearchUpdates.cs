using Base.Core;
using Base.Service;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// "Check for updates": reads the package lists of the person's own machines again, one after the other, whatever their age; a machine that refused it lately, is off or has an install of ours is left out. Apps, agents and JulOS are read with every page anyway.
/// An execute service: it asks other servers and holds no connection of the request while it waits.
/// </summary>
[NoTool("asks machines to read their package lists; no tool in V1")]
public sealed class SearchUpdates(IHubPerson people, ListRefresher refresher) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        await refresher.RefreshAll(person, c.Ct);
        return default(None);
    }
}
