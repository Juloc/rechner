using Base.Core;
using Base.Service;

namespace Rechner.Hosts;

/// <summary>The last actions the signed-in person ran on their machines (the history "Verlauf"), the newest first. Only their own: the statement names the person (DATA-03).</summary>
[NoTool("the history of the person's own actions; no tool in V1")]
public sealed class ReadActions : Service<None, List<ActionRow>>
{
    public const int Shown = 10;

    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override async ValueTask<Result<List<ActionRow>>> Run(Call<None> c) => new List<ActionRow>(await ActionLog.Recent(c.Sql, c.UserId, Shown, c.Ct));
}
