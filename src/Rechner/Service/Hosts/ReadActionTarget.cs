using Base.Core;
using Base.Service;

namespace Rechner.Hosts;

/// <summary>
/// What the confirmation page shows before the button: the machine of the person's own list (an id that is not in it, or of another person, is "not found", DATA-03) and whether it can be asked now. Needs the permission to act, like the page (SEC-03).
/// </summary>
[NoTool("the question before an action; no tool in V1")]
public sealed class ReadActionTarget(IHostSource source, IHubPerson people) : Service<ActionInput, ActionTarget>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Act);

    protected override Error? Validate(ActionInput input) => input.Check();

    protected override async ValueTask<Result<ActionTarget>> Run(Call<ActionInput> c)
    {
        var kind = ActionKinds.Parse(c.In.What)!.Value;
        var unit = c.In.Unit ?? "";
        var read = await source.Hosts(await people.Sub(c.UserId, c.Sql, c.Ct));
        if (read.Problem != HostProblem.None) return new ActionTarget(null, read.Problem, kind, unit);
        if (read.Rows.FirstOrDefault(h => h.Id == c.In.Host) is not { } host) return Error.NotFound();
        return new ActionTarget(host, host.Problem, kind, unit);
    }
}
