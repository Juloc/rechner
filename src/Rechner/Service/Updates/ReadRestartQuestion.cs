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
        var offered = !running && RestartRules.Offered(machine, reading);
        // a waiting kernel comes in with everything else that waits: the question says how much that is
        var installs = offered && RestartRules.InstallsKernel(reading!);
        // the reading the list was drawn from; a list the agent cut short is no count
        var waiting = installs ? (await hosts.Updates(person)).FirstOrDefault(h => h.HostId == c.In) : null;
        var packages = waiting is { Problem: HostProblem.None, Truncated: false } ? waiting.Packages.Count : 0;
        return new RestartQuestion(machine.Name, offered, running, installs, packages) { OnlyKernel = packages > 0 && waiting!.Packages.All(p => p.Kernel) };
    }
}
