using Base.Core;
using Base.Data;
using Base.Service;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner.Hosts;

/// <summary>What the first page is asked for: the case of the made-up machines (development only).</summary>
public sealed record OverviewQuery(string? Case = null);

/// <summary>
/// The first page: every machine, what needs a person (<see cref="NeedsRules"/>) and the four numbers. The machines and their history come from memory; one trip reads "later" and the newest runs.
/// </summary>
[NoTool("the first page's numbers; no tool in V1")]
public sealed class ReadOverview(IHostSource source, IHubPerson people, IHubLink link, MachineMemory memory, JobMemory jobs, TimeProvider time) : Service<OverviewQuery, OverviewData>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override async ValueTask<Result<OverviewData>> Run(Call<OverviewQuery> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var (problem, facts) = await Machines(source, memory, person, c.In.Case, time.GetUtcNow());
        if (problem != HostProblem.None) return new OverviewData([], new([], 0, new Dictionary<string, HostState>()), OverviewNumbers.Empty, problem);
        var now = time.GetUtcNow();
        var ids = facts.Select(f => f.Host.Id).ToArray();
        var batch = c.Sql.Batch();
        var later = NeedStore.Later(batch, c.Caller.UserId, now);
        var installs = SystemUpdates.Latest(batch, ids);
        var restarts = RestartLog.Latest(batch, ids);
        await batch.RunAsync(c.Ct);

        var running = new List<MachineJob>(jobs.Services(ids.ToHashSet(StringComparer.Ordinal)));
        foreach (var run in installs.Items.Where(r => !r.IsRepair))
            if (run.State == RunStates.Running) running.Add(new(run.HostId, NeedKind.Security, "", JobPhase.Running, run.Total > 0 ? Math.Min(99, 100 * run.Done / run.Total) : 0));
            else if (run.State == RunStates.Done && run.EndedAt is { } ended && jobs.ShowsDone(run.Id, ended)) running.Add(new(run.HostId, NeedKind.Security, "", JobPhase.Done));
            else if (run.State != RunStates.Done && run.EndedAt is { } failed && now - failed < JobMemory.News) running.Add(new(run.HostId, NeedKind.Security, "", JobPhase.Failed));
        foreach (var run in restarts.Items)
            if (run.State == RestartStates.Running)
                running.Add(new(run.HostId, NeedKind.Restart, "", JobPhase.Running, RestartRules.Live(run, await source.ReadRestart(person, run.HostId, c.Ct), now).Percent));
            else if (run.State == RestartStates.Done && run.EndedAt is { } ended && jobs.ShowsDone(run.Id, ended)) running.Add(new(run.HostId, NeedKind.Restart, "", JobPhase.Done));
            else if (run.State == RestartStates.Failed && run.EndedAt is { } failed && now - failed < JobMemory.News) running.Add(new(run.HostId, NeedKind.Restart, "", JobPhase.Failed));

        var needs = NeedsRules.Evaluate(facts, running, later.Items, now);
        var shown = facts.Select(f => f with { Host = f.Host with { State = needs.States[f.Host.Id] } }).ToList();
        return new OverviewData(shown, needs, OverviewCurves.Of(facts, now))
        {
            Site = (await link.Open(c.Ct))?.Site,
            Busy = running.Any(j => j.Phase is JobPhase.Running or JobPhase.Done),
        };
    }

    /// <summary>The machines with what is known of them, from memory (and, for a machine with a high load, its process list).</summary>
    internal static async Task<(HostProblem Problem, IReadOnlyList<MachineFacts> Machines)> Machines(IHostSource source, MachineMemory memory, string? person, string? name, DateTimeOffset now)
    {
        var read = await source.Hosts(person);
        if (read.Problem != HostProblem.None) return (read.Problem, []);
        if (source.MadeUpFacts(name) is { } made) return (HostProblem.None, made);
        var updates = (await source.Updates(person)).ToDictionary(u => u.HostId, StringComparer.Ordinal);
        var facts = new List<MachineFacts>();
        foreach (var host in read.Rows)
        {
            var history = memory.Of(host.Id);
            var waiting = updates.GetValueOrDefault(host.Id);
            var failed = host.Online ? source.ServicesKnown(person, host.Id)?.Where(s => s.State == ServiceState.Fail).Select(s => new FailedService(s.Name, s.DescriptionKey, s.Description)).ToList() : null;
            string? top = null;
            if (host.Online && NeedsRules.Sustained(history.Recent, now, m => m.Cpu, NeedsRules.LoadPercent, NeedsRules.LoadFor) is not null)
                top = (await source.Processes(person, host.Id)).Rows.OrderByDescending(p => p.Cpu).FirstOrDefault()?.Name;
            var order = waiting is { Problem: HostProblem.None } ? SystemRunRules.Order(waiting, host.NeedsReboot) : null;
            facts.Add(new MachineFacts(host, history, failed ?? [], waiting?.Packages.Count ?? host.UpdatesOpen, host.Online ? host.UpdatesSecurity : 0, top, order).Holding(waiting));
        }
        return (HostProblem.None, facts);
    }
}

/// <summary>To look at the machines, to start an update, and to act on them (shut down, restart, restart a service). Only the administrator holds them (owner, 10 Dec): the administrator holds every permission (SEC-03).</summary>
public static class RechnerPermissions
{
    public const string Read = "rechner.read", Update = "rechner.update", Act = "rechner.act";
}
