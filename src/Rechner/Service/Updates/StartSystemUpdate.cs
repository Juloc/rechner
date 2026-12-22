using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Installs all system packages of one machine of the person's own list. The row with the versions as they are now is written before the order goes out, so a restart of Rechner in the middle (an update of docker restarts it) loses nothing;
/// <see cref="SystemUpdateFollower"/> finishes it. A refusal is the error <c>sys.&lt;code&gt;</c>.
/// </summary>
[NoTool("orders an install on a machine; no tool in V1")]
public sealed class StartSystemUpdate(IHostSource hosts, IHubPerson people, NpgsqlDataSource db, UpdatesTicker ticker, WaitingCounts counts, TimeProvider time) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    public static Error Refused(string code) => Error.Conflict("sys." + code, "The system packages are not installed.");

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var read = await hosts.Hosts(person);
        if (read.Problem != HostProblem.None) return Refused(read.Problem == HostProblem.NotPermitted ? "not_permitted" : "away");
        // the id a person sends is checked against their own list first
        if (read.Rows.FirstOrDefault(h => h.Id == c.In) is not { } machine) return Error.NotFound();
        await using (var look = await SqlTx.BeginAsync(db, c.Ct))
            if ((await SystemUpdates.Latest(look, [c.In], c.Ct)).GetValueOrDefault(c.In) is { State: RunStates.Running }) return Refused("running");
        if (await hosts.ReadPackages(person, c.In) is not { } host) return Error.NotFound();
        if (SystemRunRules.Why(host) is { } why) return Refused(why);
        var now = time.GetUtcNow();
        var run = new SystemRun(Guid.CreateVersion7(now), c.In, person ?? "", c.Caller.UserId, now, null, [.. host.Packages.Select(p => new RunPackage(p.Name, p.Installed, p.New))],
            0, host.Packages.Count, RunStates.Running, null, host.Kernel || machine.NeedsReboot);
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            if (!await SystemUpdates.Open(tx, run, c.Ct)) return Refused("running");
            await tx.CommitAsync(c.Ct);
        }
        ticker.Watch(c.Caller.UserId);
        counts.Clear();
        // the order goes out whether the caller still waits or not
        var code = await hosts.InstallAll(person, c.In, run.Job, CancellationToken.None) switch
        {
            OrderResult.NotPermitted => "not_permitted",
            OrderResult.Busy => "busy",
            OrderResult.Offline => "offline",
            OrderResult.Refused => "refused",
            _ => null,                                  // taken, or no answer in time: the follower reads how it ends
        };
        if (code is null) return default(None);
        await using (var tx = await SqlTx.BeginAsync(db, CancellationToken.None))
        {
            await SystemUpdates.Finish(tx, run.Id, RunStates.Failed, code, run.Restart, 0, time.GetUtcNow(), CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }
        return Refused(code);
    }
}
