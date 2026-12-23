using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>What the page read about the packages of a machine just before it ordered their install (kind, size, source).</summary>
public sealed record RunNote(string HostId, IReadOnlyList<PackageUpdate> Read);

/// <summary>
/// Notes on the run the person has just started what the reading said about its packages, so the page of the run keeps its table and size while the run is shown, also when the machine names the packages no more. Only the caller's own running install of that
/// machine; nothing about the order or the machine changes.
/// </summary>
[NoTool("part of the post of the install question")]
public sealed class NoteRunPackages(NpgsqlDataSource db) : Service<RunNote, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    protected override async ValueTask<Result<None>> Run(Call<RunNote> c)
    {
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        if ((await SystemUpdates.Latest(tx, [c.In.HostId], c.Ct)).GetValueOrDefault(c.In.HostId) is { State: RunStates.Running or RunStates.Done } run && run.StartedBy == c.Caller.UserId)
        {
            await SystemUpdates.Describe(tx, run, c.In.Read, c.Ct);
            await tx.CommitAsync(c.Ct);
        }
        return default(None);
    }
}
