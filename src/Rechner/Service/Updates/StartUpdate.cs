using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Starts one update of the person's own list. An execute service: it calls another server and holds no connection of the request while it waits. The order goes out whether the caller still waits or not.
/// A refusal is the error <c>upd.&lt;code&gt;</c>. A skipped one is started only from a page that knew it was skipped.
/// </summary>
[NoTool("starts an update on another server; no tool in V1")]
public sealed class StartUpdate(IUpdateSource updates, IHubPerson people, NpgsqlDataSource db) : Service<UpdateOrder, None>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    public static Error Refused(string code) => Error.Conflict("upd." + code, "The update was not started.");

    protected override async ValueTask<Result<None>> Run(Call<UpdateOrder> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var list = await updates.List(person, c.Ct);
        if (list.Problem != UpdateProblem.None) return Refused(list.Problem == UpdateProblem.NoRight ? "not_permitted" : list.Problem == UpdateProblem.NoPerson ? "unknown_person" : "away");
        // every id a person sends is checked against their own list first
        if (list.Items.FirstOrDefault(i => i.Id == c.In.Id) is not { } item) return Error.NotFound();
        if (!item.Startable) return Refused("not_yet");
        if (list.Unchecked && RunningVersions.Checked(item)) return Refused("unchecked");
        if (item.State == UpdateStates.Running) return Refused("running");
        if (item.State == UpdateStates.Done) return Refused("current");
        if (!c.In.Skipped && SkipRules.IsSkipped(BoardRules.Row(item), await Own(db, c.Caller.UserId, list, c.Ct))) return Refused("skipped");
        var started = await updates.Start(person, item.Id, CancellationToken.None);
        return started.Refusal is { } no ? Refused(no) : default(None);
    }

    internal static async ValueTask<IReadOnlyDictionary<string, string>> Own(NpgsqlDataSource db, Guid user, UpdateListing list, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        return SkipRules.Merge(await Skips.Of(tx, user, ct), list.Skipped);
    }
}

/// <summary>Starts every update that "Update all" takes (<see cref="BoardRules.InAll"/>), may start now and is not skipped, JulOS itself last. Each start is an order of its own: a refusal of one does not stop the others; the answer says how many were refused.</summary>
[NoTool("starts updates on another server; no tool in V1")]
public sealed class StartAllUpdates(IUpdateSource updates, IHubPerson people, NpgsqlDataSource db, StartedUpdates batches) : Service<None, StartAllResult>
{
    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Update);

    protected override async ValueTask<Result<StartAllResult>> Run(Call<None> c)
    {
        var person = await people.SubOwn(c.Caller.UserId, c.Ct);
        var list = await updates.List(person, c.Ct);
        if (list.Problem != UpdateProblem.None) return StartUpdate.Refused(list.Problem == UpdateProblem.NoRight ? "not_permitted" : "away");
        if (list.Unchecked && BoardRules.InAll(UpdateStates.App)) return StartUpdate.Refused("unchecked");
        var started = new List<string>();
        var refused = 0;
        var skips = await StartUpdate.Own(db, c.Caller.UserId, list, c.Ct);
        foreach (var item in BoardRules.StartOrder(list.Items).Where(i => !SkipRules.IsSkipped(BoardRules.Row(i), skips)))
            if ((await updates.Start(person, item.Id, CancellationToken.None)).Refusal is null) started.Add(item.Id); else refused++;
        batches.All(person, started, refused);
        return new StartAllResult(started.Count, refused);
    }
}
