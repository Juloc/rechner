using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary><paramref name="Id"/> is the update, <paramref name="Mark"/> the version (or package set) the person saw on the page.</summary>
public sealed record SkipInput(string Id, string Mark);

/// <summary>One update of the person's own list, read for an order: the row as the list shows it, and what the list says about every update (<see cref="Marks"/>, by id).</summary>
internal sealed record OwnUpdate(BoardRow Row, IReadOnlyDictionary<string, string> Marks, IReadOnlyDictionary<string, string>? Held)
{
    /// <summary>Null when the id is not in the person's own list (the same as one that does not exist).</summary>
    public static async ValueTask<OwnUpdate?> Find(IHostSource hosts, IUpdateSource updates, NpgsqlDataSource db, BrokenWatch watch, DateTimeOffset now, string? person, string id, CancellationToken ct)
    {
        var list = await updates.List(person, ct);
        var marks = list.Items.ToDictionary(i => i.Id, i => i.To, StringComparer.Ordinal);
        var read = await hosts.UpdateHosts(person);
        IReadOnlyList<HostUpdates> packages = read.Problem == HostProblem.None ? await hosts.Updates(person) : [];
        foreach (var p in packages) marks[BoardRules.SystemId(p.HostId)] = SkipRules.Mark(p.Packages);
        if (!id.StartsWith("system:", StringComparison.Ordinal))
            return list.Items.FirstOrDefault(i => i.Id == id) is { } item ? new(BoardRules.Row(item), marks, list.Skipped) : null;
        var host = id["system:".Length..];
        if (read.Rows.FirstOrDefault(h => h.Id == host) is not { } machine || packages.FirstOrDefault(p => p.HostId == host) is not { } found) return null;
        await using var tx = await SqlTx.BeginAsync(db, ct);
        var run = (await SystemUpdates.Latest(tx, [host], ct)).GetValueOrDefault(host);
        return new(BoardRules.SystemRow(watch.Apply(found, run, now), run, now, machine.Os), marks, list.Skipped);
    }
}

/// <summary>
/// Puts one waiting update of the person's own list aside, for exactly the version that waits. Nothing on any machine changes. A version that is no longer the one the person saw is refused (<c>upd.changed</c>).
/// </summary>
[NoTool("the updates page's list; no tool in V1")]
public sealed class SkipUpdate(IHostSource hosts, IUpdateSource updates, IHubPerson people, NpgsqlDataSource db, BrokenWatch watch, WaitingCounts counts, TimeProvider time) : Service<SkipInput, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    private static Error Refused(string code) => Error.Conflict("upd." + code, "The update was not skipped.");

    protected override async ValueTask<Result<None>> Run(Call<SkipInput> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var now = time.GetUtcNow();
        if (await OwnUpdate.Find(hosts, updates, db, watch, now, person, c.In.Id, c.Ct) is not { } own) return Error.NotFound();
        if (own.Row.Mark != c.In.Mark) return Refused("changed");
        if (!SkipRules.CanSkip(own.Row)) return Refused("running");
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        await Skips.Put(tx, c.Caller.UserId, own.Row.Id, own.Row.Mark, now, c.Ct);
        var stale = SkipRules.Stale(await Skips.Of(tx, c.Caller.UserId, c.Ct), own.Marks, now);
        if (stale.Count > 0) await Skips.Remove(tx, c.Caller.UserId, stale, c.Ct);
        await tx.CommitAsync(c.Ct);
        counts.Move(person, 1);
        return default(None);
    }
}

/// <summary>Shows a skipped update again ("Show after all").</summary>
[NoTool("the updates page's list; no tool in V1")]
public sealed class UnskipUpdate(IHostSource hosts, IUpdateSource updates, IHubPerson people, NpgsqlDataSource db, BrokenWatch watch, WaitingCounts counts, TimeProvider time) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        if (await OwnUpdate.Find(hosts, updates, db, watch, time.GetUtcNow(), person, c.In, c.Ct) is not { } own) return Error.NotFound();
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        var removed = await Skips.Remove(tx, c.Caller.UserId, [own.Row.Id], c.Ct);
        await tx.CommitAsync(c.Ct);
        updates.Shown(person, own.Row.Id);
        if (removed > 0 || own.Held?.ContainsKey(own.Row.Id) == true) counts.Move(person, -1);
        return default(None);
    }
}
