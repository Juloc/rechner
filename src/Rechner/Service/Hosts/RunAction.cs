using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Rechner.Hosts;

/// <summary>
/// Restarts or shuts down a machine, or starts, stops or restarts one of its services, through the machine's agent (the agent door of JulOS), and writes the line of the history. The person's own button is the confirmation (decision 466, AUTH-15, purpose
/// <see cref="Purpose"/>: the form carries it). Only a machine of the person's own list is asked (DATA-03); the history line belongs to the person.
/// <para>
/// An Execute service on purpose (SVC-01): the call to the agent can take two minutes and must not hold a transaction or a connection of the request; the history is written in a transaction of its own after the answer, whatever it was (a refusal of the agent is
/// a line too). The answer is the outcome: the page shows its word.
/// </para>
/// </summary>
[NoTool("an action on a machine, confirmed by the person's own button; never a tool in V1")]
public sealed class RunAction(IHostSource source, IHubPerson people, NpgsqlDataSource db, TimeProvider time) : Service<ActionInput, ActionOutcome>
{
    public const string Purpose = "rechner.act";

    public override ServiceInfo Info => new(Op.Execute, RechnerPermissions.Act) { StepUp = Purpose };

    protected override Error? Validate(ActionInput input) => input.Check();

    protected override async ValueTask<Result<ActionOutcome>> Run(Call<ActionInput> c)
    {
        var kind = ActionKinds.Parse(c.In.What)!.Value;
        var hostId = c.In.Host!;
        string? person;
        await using (var scope = new SqlScope(db)) person = await people.Sub(c.UserId, scope, c.Ct);
        // the machine must be in the person's own list: an id that is not (or of another person) is "not found" and nothing is sent
        if ((await source.Hosts(person)).Rows.FirstOrDefault(h => h.Id == hostId) is not { } host) return Error.NotFound();
        var started = time.GetUtcNow();
        var outcome = ActionKinds.IsService(kind) ? await source.ControlService(person, hostId, kind, c.In.Unit!) : await source.Power(person, hostId, kind);
        if (outcome is null) return Error.NotFound();
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        await ActionLog.Write(tx, c.UserId, hostId, host.Name, kind, c.In.Unit ?? "", started, outcome.Word, c.Ct);
        await tx.CommitAsync(c.Ct);
        c.Wrote();
        return outcome;
    }
}
