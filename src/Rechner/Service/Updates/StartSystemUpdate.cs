using Base.Accounts;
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
public sealed class StartSystemUpdate(IHostSource hosts, IHubPerson people, NpgsqlDataSource db, UpdatesTicker ticker, WaitingCounts counts, MachineLocks locks, BrokenWatch watch, AuditStore audit, TimeProvider time) : Service<SystemStart, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    public static Error Refused(string code) => Error.Conflict("sys." + code, "The system packages are not installed.");

    protected override async ValueTask<Result<None>> Run(Call<SystemStart> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var read = await hosts.Hosts(person);
        if (read.Problem != HostProblem.None) return Refused(read.Problem == HostProblem.NotPermitted ? "not_permitted" : "away");
        var id = c.In.HostId;
        // the id a person sends is checked against their own list first
        if (read.Rows.FirstOrDefault(h => h.Id == id) is not { } machine) return Error.NotFound();
        using var mine = await locks.TryEnter(id, TimeSpan.FromSeconds(3), c.Ct);
        if (mine is null) return Refused("busy");
        if (await Held(db, id, c.Ct) is { } held) return Refused(held);
        if (await StillWorks(db, hosts, person, id, c.Ct)) return Refused("wait");
        if (await hosts.ReadPackages(person, id) is not { } host) return Error.NotFound();
        // half set up for a moment only is not said to need a repair
        if (SystemRunRules.Why(watch.Apply(host, null, time.GetUtcNow())) is { } why) return Refused(why);
        var goes = SystemRunRules.Goes(host).ToList();
        var restart = host.Kernel || machine.NeedsReboot;
        // what goes in is what the person confirmed: else the question again, with what waits now
        if (SystemRunRules.Changed(c.In, goes, restart)) return Refused("changed");
        var now = time.GetUtcNow();
        var run = new SystemRun(Guid.CreateVersion7(now), id, person ?? "", c.Caller.UserId, now, null, [.. goes.Select(p => new RunPackage(p.Name, p.Installed, p.New, p.Kind == PackageKind.Security))],
            0, goes.Count, RunStates.Running, null, restart);
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            if (!await SystemUpdates.Open(tx, run, c.Ct)) return Refused("running");
            await tx.CommitAsync(c.Ct);
        }
        ticker.Watch(c.Caller.UserId);
        counts.Clear();
        await audit.AddAsync(c.Caller.Name, Orders.UpdateEvent, detail: machine.Name, ct: CancellationToken.None);
        // the order goes out whether the caller still waits or not
        var code = await Settle(db, run, await hosts.InstallAll(person, id, run.Job, CancellationToken.None), time);
        if (code is null) return default(None);
        return Refused(code);
    }

    /// <summary>After a run whose end was open: a package program in the process list now.</summary>
    internal static async Task<bool> StillWorks(NpgsqlDataSource db, IHostSource hosts, string? person, string host, CancellationToken ct)
    {
        SystemRun? last;
        await using (var look = await SqlTx.BeginAsync(db, ct)) last = (await SystemUpdates.Latest(look, [host], ct)).GetValueOrDefault(host);
        return SystemRunRules.WasOpen(last) && await PackagePrograms.See(hosts, person, host) == ProgramSight.Running;
    }

    /// <summary>Why the newest run of this machine allows no new order, or null.</summary>
    internal static async Task<string?> Held(NpgsqlDataSource db, string host, CancellationToken ct)
    {
        await using var look = await SqlTx.BeginAsync(db, ct);
        var last = (await SystemUpdates.Latest(look, [host], ct)).GetValueOrDefault(host);
        if (last is { State: RunStates.Running }) return "running";
        return SystemRunRules.MayStillRun(last) ? "wait" : null;
    }

    /// <summary>Writes what the answer to an order says about the row; the refusal's code, or null when the order may run.</summary>
    internal static async Task<string?> Settle(NpgsqlDataSource db, SystemRun run, OrderResult result, TimeProvider time)
    {
        // only an answer that proves nothing started ends the row here; without an answer the follower reads how it ends
        var code = result switch
        {
            OrderResult.NotPermitted => "not_permitted",
            OrderResult.Busy => "busy",
            OrderResult.Offline => "offline",
            OrderResult.Refused => "refused",
            _ => null,
        };
        await using var tx = await SqlTx.BeginAsync(db, CancellationToken.None);
        if (result == OrderResult.Taken) await SystemUpdates.Confirm(tx, run.Id, CancellationToken.None);
        // busy: another job runs, this one is as if never asked for
        else if (result == OrderResult.Busy) await SystemUpdates.Remove(tx, run.Id, CancellationToken.None);
        else if (code is not null) await SystemUpdates.Finish(tx, run.Id, RunStates.Failed, code, run.Restart, 0, time.GetUtcNow(), CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        return code;
    }
}
