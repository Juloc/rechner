using Base.Core;
using Base.Service;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>What the question before a restart shows. Only a machine of the person's own list.</summary>
[NoTool("the question page of a restart; no tool in V1")]
public sealed class ReadRestartQuestion(IHostSource hosts, IHubPerson people) : Service<string, RestartQuestion>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Update);

    protected override async ValueTask<Result<RestartQuestion>> Run(Call<string> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = await hosts.UpdateHosts(person);
        if (read.Rows.FirstOrDefault(h => h.Id == c.In) is not { } machine) return Error.NotFound();
        var reading = await hosts.ReadRestart(person, c.In, c.Ct);
        var last = (await RestartLog.Latest(c.Sql, [c.In], c.Ct)).GetValueOrDefault(c.In);
        var running = last is { State: RestartStates.Running };
        return new RestartQuestion(machine.Name, !running && RestartRules.Offered(machine, reading), running);
    }
}
