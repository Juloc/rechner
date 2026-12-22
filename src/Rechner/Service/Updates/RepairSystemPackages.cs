using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Repairs the half set up packages of one machine of the person's own list, under the same rules as <see cref="StartSystemUpdate"/>: one run per machine, the machine's lock, nothing while a package program may still run.
/// Its row has no packages (<see cref="SystemRun.IsRepair"/>); <see cref="SystemUpdateFollower"/> finishes it. A refusal is the error <c>sys.&lt;code&gt;</c>.
/// </summary>
[NoTool("orders a repair on a machine; no tool in V1")]
public sealed class RepairSystemPackages(IHostSource hosts, IHubPerson people, NpgsqlDataSource db, UpdatesTicker ticker, WaitingCounts counts, MachineLocks locks, BrokenWatch watch, TimeProvider time) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        var id = c.In;
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var read = await hosts.Hosts(person);
        if (read.Problem != HostProblem.None) return StartSystemUpdate.Refused(read.Problem == HostProblem.NotPermitted ? "not_permitted" : "away");
        if (!read.Rows.Any(h => h.Id == id)) return Error.NotFound();
        using var mine = await locks.TryEnter(id, TimeSpan.FromSeconds(3), c.Ct);
        if (mine is null) return StartSystemUpdate.Refused("busy");
        if (await StartSystemUpdate.Held(db, id, c.Ct) is { } held) return StartSystemUpdate.Refused(held);
        // half set up is also what a package program at work looks like
        if (await PackagePrograms.See(hosts, person, id) == ProgramSight.Running) return StartSystemUpdate.Refused("wait");
        if (await hosts.ReadPackages(person, id) is not { } host) return Error.NotFound();
        SystemRun? last;
        await using (var look = await SqlTx.BeginAsync(db, c.Ct)) last = (await SystemUpdates.Latest(look, [id], c.Ct)).GetValueOrDefault(id);
        // a fresh audit, and quiet long enough
        if (SystemRunRules.WhyNotRepair(watch.Apply(host, last, time.GetUtcNow())) is { } why) return StartSystemUpdate.Refused(why);
        var now = time.GetUtcNow();
        var run = new SystemRun(Guid.CreateVersion7(now), id, person ?? "", c.Caller.UserId, now, null, [], 0, 0, RunStates.Running, null, false);
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            if (!await SystemUpdates.Open(tx, run, c.Ct)) return StartSystemUpdate.Refused("running");
            await tx.CommitAsync(c.Ct);
        }
        ticker.Watch(c.Caller.UserId);
        counts.Clear();
        var code = await StartSystemUpdate.Settle(db, run, await hosts.Repair(person, id, run.Job, CancellationToken.None), time);
        if (code is null) return default(None);
        return StartSystemUpdate.Refused(code);
    }
}
