using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>Runs the way back again for the containers a restart left missing, on a machine of the person's own list. The restart's row runs again while it does.</summary>
[NoTool("orders a repair on a machine; no tool in V1")]
public sealed class RepairRestart(IHostSource hosts, IHubPerson people, NpgsqlDataSource db, UpdatesTicker ticker, MachineLocks locks, TimeProvider time) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        var id = c.In;
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var read = await hosts.UpdateHosts(person);
        if (read.Problem != HostProblem.None) return StartSystemUpdate.Refused(read.Problem == HostProblem.NotPermitted ? "not_permitted" : "away");
        if (!read.Rows.Any(h => h.Id == id)) return Error.NotFound();
        using var mine = await locks.TryEnter(id, TimeSpan.FromSeconds(3), c.Ct);
        if (mine is null) return StartSystemUpdate.Refused("busy");
        RestartRun? last;
        await using (var look = await SqlTx.BeginAsync(db, c.Ct)) last = (await RestartLog.Latest(look, [id], c.Ct)).GetValueOrDefault(id);
        if (last is { State: RestartStates.Running }) return StartSystemUpdate.Refused("running");
        var reading = await hosts.ReadRestart(person, id, c.Ct);
        if (last is not { State: RestartStates.Partial or RestartStates.Failed } || reading is not { Problem: HostProblem.None }) return StartSystemUpdate.Refused("refused");
        // all came back since the page was made: the list shows that
        if (reading.Phase == RestartPhases.Done) return default(None);
        if (reading.Phase is not (RestartPhases.Partial or RestartPhases.Failed) || !RestartRules.Fixable(reading.Missing)) return StartSystemUpdate.Refused("refused");
        var now = time.GetUtcNow();
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            if (!await RestartLog.Reopen(tx, last.Id, now, c.Ct)) return StartSystemUpdate.Refused("running");
            await tx.CommitAsync(c.Ct);
        }
        ticker.Watch(c.Caller.UserId);
        var run = last with { State = RestartStates.Running, Code = "repair", StartedAt = now, EndedAt = null };
        // a job number of its own: the agent runs a job once
        var code = await StartRestart.Settle(db, run, await hosts.RepairRestart(person, id, Guid.CreateVersion7(now).ToString("N"), CancellationToken.None), time);
        if (code is null) return default(None);
        // only the codes with words of their own are shown as they are
        return StartSystemUpdate.Refused(code is "busy" or "not_permitted" or "offline" ? code : "refused");
    }
}
