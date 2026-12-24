using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Updates;

namespace Rechner.Hosts;

/// <summary>A machine to act on.</summary>
public sealed record MachineRef(string HostId);

/// <summary>Which question: about the shutdown, or about a restart (of the machine or a service).</summary>
public sealed record QuestionOf(string HostId, bool Shutdown = false);

/// <summary>A service of a machine to restart.</summary>
public sealed record UnitRef(string HostId, string Unit);

/// <summary>What the question before an order shows. <paramref name="KernelStays"/>: a kernel waits that a plain restart does not put in. <paramref name="Lock"/>: why there is no shutdown, then nothing is asked. <paramref name="Docker"/>: the machine runs Docker, so JulOS may run on it. <paramref name="Guests"/>: other machines run on it.</summary>
public sealed record OrderQuestion(string Name, bool Online, bool Docker, bool Guests = false, ShutdownLock Lock = ShutdownLock.None, string? Carrier = null, bool KernelStays = false);

/// <summary>
/// What the orders share: the machine is one of the person's own, it answers, no other run of this app is at work on it, and the order stands in the person's history (every order, also a refused one of the agent).
/// </summary>
public static class Orders
{
    public const string ShutdownEvent = "machine.shutdown", RebootEvent = "machine.restart", ServiceEvent = "service.restart", UpdateEvent = "machine.update";

    public static Error Refused(string code) => Error.Conflict("sys." + code, "The order was not carried out.");

    internal static async Task<(Error? Error, HostSummary? Machine, string? Person)> Own(IHostSource hosts, IHubPerson people, Caller caller, string hostId, CancellationToken ct)
    {
        var person = await people.SubOwn(caller.UserId, ct);
        var read = await hosts.Hosts(person);
        if (read.Problem != HostProblem.None) return (Refused(read.Problem == HostProblem.NotPermitted ? "not_permitted" : "away"), null, person);
        if (read.Rows.FirstOrDefault(h => h.Id == hostId) is not { } machine) return (Error.NotFound(), null, person);
        return machine.Online ? (null, machine, person) : (Refused("offline"), null, person);
    }

    internal static Error? Of(RestartOrder order) => order.Result switch
    {
        OrderResult.NotPermitted => Refused("not_permitted"),
        OrderResult.Offline => Refused("offline"),
        OrderResult.Busy => Refused("busy"),
        OrderResult.Refused => Refused("refused"),
        _ => null,
    };
}

/// <summary>What the question before shutting down or restarting shows.</summary>
[NoTool("the question before an order; no tool in V1")]
public sealed class ReadOrderQuestion(IHostSource hosts, IHubPerson people) : Service<QuestionOf, OrderQuestion>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Act);

    protected override async ValueTask<Result<OrderQuestion>> Run(Call<QuestionOf> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = await hosts.Hosts(person);
        if (read.Rows.FirstOrDefault(h => h.Id == c.In.HostId) is not { } m) return Error.NotFound();
        // the system's name too: a machine whose packages could not be read says nothing about its guests
        var guests = m.Proxmox || (await hosts.Updates(person)).Any(u => u.HostId == m.Id && u.Guests);
        var why = m.Container ? ShutdownLock.Container : c.In.Shutdown && m.Online ? await PowerOrders.Lock(hosts, person, m) : ShutdownLock.None;
        return new OrderQuestion(m.Name, m.Online, m.Docker, guests, why, m.Carrier, m.KernelWaits && !m.Proxmox);
    }
}

/// <summary>Shuts a machine down. It can only be switched on at the machine again (or woken by the network), so the page asks first. A machine that others or JulOS may run on is refused here, whoever asks (<see cref="ShutdownRules"/>).</summary>
[NoTool("shuts a machine down; no tool until the person's confirmation is built for it")]
public sealed class ShutDownMachine(IHostSource hosts, IHubPerson people, NpgsqlDataSource db, AuditStore audit, MachineLocks locks) : Service<MachineRef, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Act);

    protected override ValueTask<Result<None>> Run(Call<MachineRef> c) =>
        PowerOrders.Send(c.Caller, c.In.HostId, Orders.ShutdownEvent, hosts, people, db, audit, locks, (person, job) => hosts.PowerOff(person, c.In.HostId, job, CancellationToken.None), c.Ct,
            async (person, machine) => await PowerOrders.Lock(hosts, person, machine) is var why and not ShutdownLock.None ? Orders.Refused(ShutdownRules.Code(why)) : null);
}

/// <summary>
/// Restarts a machine. One that waits for a restart of the updates page (<see cref="RestartRules.Offered"/>) is handed over to <see cref="StartRestart"/>, which puts the waiting kernel in first, so no road skips it; any other one restarts as it is.
/// </summary>
[NoTool("restarts a machine; no tool until the person's confirmation is built for it")]
public sealed class RestartMachine(IHostSource hosts, IHubPerson people, NpgsqlDataSource db, AuditStore audit, MachineLocks locks, Permissions permissions, UpdatesTicker ticker, TimeProvider time) : Service<MachineRef, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Act);

    protected override async ValueTask<Result<None>> Run(Call<MachineRef> c)
    {
        var (error, machine, person) = await Orders.Own(hosts, people, c.Caller, c.In.HostId, c.Ct);
        if (error is not null) return error;
        if (machine!.Container) return Orders.Refused(ShutdownRules.Code(ShutdownLock.Container));
        if (RestartRules.Offered(machine, await hosts.ReadRestart(person, c.In.HostId, c.Ct)))
            return permissions.Has(c.Caller.Role, RechnerPermissions.Update) ? await StartRestart.Go(hosts, people, db, ticker, locks, audit, time, c.Caller, c.In.HostId, c.Ct) : Error.Forbidden();
        return await PowerOrders.Send(c.Caller, c.In.HostId, Orders.RebootEvent, hosts, people, db, audit, locks, (who, job) => hosts.Reboot(who, c.In.HostId, job, CancellationToken.None), c.Ct);
    }
}

internal static class PowerOrders
{
    // the process list is asked only when the machine's own word leaves it open
    public static async ValueTask<ShutdownLock> Lock(IHostSource hosts, string? person, HostSummary machine) =>
        machine.Shutdown != ShutdownLock.None ? machine.Shutdown : ShutdownRules.Before(machine, await hosts.Processes(person, machine.Id));

    public static async ValueTask<Result<None>> Send(Caller caller, string hostId, string what, IHostSource hosts, IHubPerson people, NpgsqlDataSource db, AuditStore audit, MachineLocks locks,
        Func<string?, string, ValueTask<RestartOrder>> order, CancellationToken ct, Func<string?, HostSummary, ValueTask<Error?>>? refuse = null)
    {
        var (error, machine, person) = await Orders.Own(hosts, people, caller, hostId, ct);
        if (error is not null) return error;
        if (refuse is not null && await refuse(person, machine!) is { } no) return no;
        using var mine = await locks.TryEnter(hostId, TimeSpan.FromSeconds(3), ct);
        if (mine is null) return Orders.Refused("busy");
        // an install or a restart of this app must not be cut off in the middle
        if (await StartSystemUpdate.Held(db, hostId, ct) is { } held) return Orders.Refused(held);
        await using (var look = await SqlTx.BeginAsync(db, ct))
            if ((await RestartLog.Latest(look, [hostId], ct)).GetValueOrDefault(hostId) is { State: RestartStates.Running }) return Orders.Refused("running");
        var result = await order(person, Guid.CreateVersion7().ToString("N"));
        await audit.AddAsync(caller.Name, what, detail: machine!.Name + " (" + result.Result.ToString().ToLowerInvariant() + ")", ct: CancellationToken.None);
        return Orders.Of(result) is { } refused ? refused : default(None);
    }
}

/// <summary>
/// Restarts one service of a machine. Only a service the machine itself lists. The agent answers when it is done, so the order runs beside the post and the key follows it (<see cref="JobMemory"/>).
/// </summary>
[NoTool("restarts a service; no tool until the person's confirmation is built for it")]
public sealed class RestartService(IHostSource hosts, IHubPerson people, AuditStore audit, JobMemory jobs, ILogger<RestartService> log) : Service<UnitRef, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Act);

    protected override async ValueTask<Result<None>> Run(Call<UnitRef> c)
    {
        var (error, machine, person) = await Orders.Own(hosts, people, c.Caller, c.In.HostId, c.Ct);
        if (error is not null) return error;
        var units = await hosts.Services(person, c.In.HostId);
        if (units.Problem != HostProblem.None) return Orders.Refused(units.Problem == HostProblem.NotPermitted ? "not_permitted" : "away");
        if (units.Rows.All(u => u.Name != c.In.Unit)) return Error.NotFound();
        if (!jobs.TryStart(c.In.HostId, c.In.Unit)) return Orders.Refused("running");
        await audit.AddAsync(c.Caller.Name, Orders.ServiceEvent, detail: machine!.Name + ": " + c.In.Unit, ct: CancellationToken.None);
        _ = Carry(person, c.In.HostId, c.In.Unit);
        return default(None);
    }

    private async Task Carry(string? person, string host, string unit)
    {
        var phase = JobPhase.Failed;
        try
        {
            var order = await hosts.RestartService(person, host, unit, Guid.CreateVersion7().ToString("N"), CancellationToken.None);
            // what the machine says afterwards counts, also when the answer came too late
            if (order.Result is OrderResult.Taken or OrderResult.Pending && (await hosts.Services(person, host)).Rows.FirstOrDefault(u => u.Name == unit) is { State: not ServiceState.Fail }) phase = JobPhase.Done;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { log.LogWarning(e, "A service could not be restarted."); }
        jobs.End(host, unit, phase);
    }
}
