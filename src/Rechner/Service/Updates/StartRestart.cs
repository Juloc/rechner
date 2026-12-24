using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Restarts one machine of the person's own list. The row is written before the order goes out (Rechner itself may run on that machine); <see cref="RestartFollower"/> finishes it. A refusal is the error <c>sys.&lt;code&gt;</c>.
/// </summary>
[NoTool("orders a restart of a machine; no tool in V1")]
public sealed class StartRestart(IHostSource hosts, IHubPerson people, NpgsqlDataSource db, UpdatesTicker ticker, MachineLocks locks, AuditStore audit, TimeProvider time) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        var id = c.In;
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var read = await hosts.UpdateHosts(person);
        if (read.Problem != HostProblem.None) return StartSystemUpdate.Refused(read.Problem == HostProblem.NotPermitted ? "not_permitted" : "away");
        // the id a person sends is checked against their own list first
        if (read.Rows.FirstOrDefault(h => h.Id == id) is not { } machine) return Error.NotFound();
        using var mine = await locks.TryEnter(id, TimeSpan.FromSeconds(3), c.Ct);
        if (mine is null) return StartSystemUpdate.Refused("busy");
        RestartRun? last;
        await using (var look = await SqlTx.BeginAsync(db, c.Ct)) last = (await RestartLog.Latest(look, [id], c.Ct)).GetValueOrDefault(id);
        if (last is { State: RestartStates.Running }) return StartSystemUpdate.Refused("running");
        if (await StartSystemUpdate.Held(db, id, c.Ct) is { } held) return StartSystemUpdate.Refused(held);
        var reading = await hosts.ReadRestart(person, id, c.Ct);
        if (!RestartRules.Offered(machine, reading)) return StartSystemUpdate.Refused("refused");
        var now = time.GetUtcNow();
        var run = new RestartRun(Guid.CreateVersion7(now), id, person ?? "", c.Caller.UserId, now, null, RestartStates.Running, null);
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            if (!await RestartLog.Open(tx, run, c.Ct)) return StartSystemUpdate.Refused("running");
            await tx.CommitAsync(c.Ct);
        }
        ticker.Watch(c.Caller.UserId);
        await audit.AddAsync(c.Caller.Name, Orders.RebootEvent, detail: machine.Name, ct: CancellationToken.None);
        // the order goes out whether the caller still waits or not
        // a refusal of the order ends the run with its code: the row in the list says it
        await Settle(db, run, await hosts.Restart(person, id, run.Job, RestartRules.InstallsKernel(reading!), CancellationToken.None), time);
        return default(None);
    }

    /// <summary>Writes what the answer to an order says about the row; the refusal's code, or null when the order may run. Without an answer the row stays open: nobody knows, and the follower reads the state.</summary>
    internal static async Task<string?> Settle(NpgsqlDataSource db, RestartRun run, RestartOrder order, TimeProvider time)
    {
        // the agent has nothing left to repair: what it says now is read, this is no error
        if (run.IsRepair && order.Code == "not_partial") return null;
        var code = order.Result switch
        {
            OrderResult.NotPermitted => "not_permitted",
            OrderResult.Offline => "offline",
            OrderResult.Busy => order.Code is { Length: > 0 } told ? RestartRules.Word(told) : "busy",
            OrderResult.Refused => order.Code is { Length: > 0 } why ? RestartRules.Word(why) : "refused",
            _ => null,
        };
        if (code is null) return null;
        await using var tx = await SqlTx.BeginAsync(db, CancellationToken.None);
        // a "Fix" that did not start leaves the restart as partial as it was
        await RestartLog.Finish(tx, run.Id, run.IsRepair ? RestartStates.Partial : RestartStates.Failed, code, time.GetUtcNow(), CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        return code;
    }
}
