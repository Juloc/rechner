using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Rechner.Hosts;

/// <summary>Which need: its id, and the case of the made-up machines it was shown in.</summary>
public sealed record NeedRef(string Id, string? Case = null);

/// <summary>"Later": the need is gone for a day, and comes back early when it gets worse. Only for the person who pressed.</summary>
[NoTool("putting a row off is the person's own glance; no tool in V1")]
public sealed class LaterNeed(IHostSource source, IHubPerson people, MachineMemory memory, NpgsqlDataSource db, TimeProvider time) : Service<NeedRef, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Read);

    protected override async ValueTask<Result<None>> Run(Call<NeedRef> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var now = time.GetUtcNow();
        var (problem, facts) = await ReadOverview.Machines(source, memory, person, c.In.Case, now);
        // what is put off is what the rule says now: its level and value are never taken from the request
        var need = problem == HostProblem.None ? NeedsRules.Evaluate(facts, [], [], now).Needs.FirstOrDefault(n => n.Id == c.In.Id && n.Level != NeedLevel.Note) : null;
        if (need is null) return Error.NotFound();
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        await NeedStore.Put(tx, c.Caller.UserId, new(need.Id, need.Level, need.Value, now + NeedsRules.LaterFor), now, c.Ct);
        await tx.CommitAsync(c.Ct);
        return default(None);
    }
}

/// <summary>Takes "Later" back.</summary>
[NoTool("takes back a person's own 'later'; no tool in V1")]
public sealed class ShowNeed(NpgsqlDataSource db) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Read);

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        await NeedStore.Remove(tx, c.Caller.UserId, c.In, c.Ct);
        await tx.CommitAsync(c.Ct);
        return default(None);
    }
}
