using Base.Core;
using Base.Service;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// One update by its id, only one of the person's own list: an app, the agents of a machine or JulOS (with its job), or the system packages of one of their machines (with the packages that match the filter and the search).
/// An id that is not in the list is not found, the same as one that does not exist.
/// </summary>
[NoTool("the updates page's detail; no tool in V1")]
public sealed class ReadUpdate(IHostSource hosts, IUpdateSource updates, IHubPerson people, UpdatesTicker ticker, ListRefresher refresher, BrokenWatch watch, WaitingCounts counts, TimeProvider time) : Service<UpdateDetailQuery, UpdateDetail>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override Error? Validate(UpdateDetailQuery input)
    {
        var v = new Validator();
        v.OptionalText("q", input.Search, 100);
        v.OptionalText("id", input.Id, 100);
        return v.Error;
    }

    protected override async ValueTask<Result<UpdateDetail>> Run(Call<UpdateDetailQuery> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        if (c.In.Id.StartsWith("system:", StringComparison.Ordinal)) return await SystemPackages(person, c);
        var list = await updates.List(person, c.Ct);
        if (list.Problem != UpdateProblem.None) return new UpdateDetail(null, list.Problem);
        if (list.Items.FirstOrDefault(i => i.Id == c.In.Id) is not { } item) return Error.NotFound();
        // the last job is shown only while it is what the item says: a ready item waits for a new version
        var job = item.JobId is { } id && item.State != UpdateStates.Ready ? await updates.Job(person, id, c.Ct) : null;
        if (item.State == UpdateStates.Running) ticker.Watch(c.Caller.UserId);
        var row = BoardRules.Row(item, job);
        // an app and JulOS run on the one machine that runs docker, when there is one
        if (item.Kind != UpdateStates.Agent && BoardRules.DockerMachine((await hosts.UpdateHosts(person)).Rows) is { } docker) row = row with { Machine = docker.Name };
        else if (item.Kind != UpdateStates.Agent) row = row with { Machine = "" };
        var skips = SkipRules.Merge(await Skips.Of(c.Sql, c.Caller.UserId, c.Ct), list.Skipped);
        // the badge of the menu, before the list was ever read: what this reading can tell of the apps and agents
        var waiting = list.Items.Where(i => i.State is UpdateStates.Ready or UpdateStates.Running).Select(i => BoardRules.Row(i)).ToList();
        counts.Learn(person, waiting.Any(r => r.Security && !SkipRules.IsSkipped(r, skips)), waiting.Count(r => SkipRules.IsSkipped(r, skips)));
        return new UpdateDetail(row, UpdateProblem.None, Skipped: SkipRules.IsSkipped(row, skips));
    }

    private async ValueTask<Result<UpdateDetail>> SystemPackages(string? person, Call<UpdateDetailQuery> c)
    {
        var q = c.In;
        var read = await hosts.UpdateHosts(person);
        if (read.Problem != HostProblem.None) return new UpdateDetail(null, UpdateProblem.None, read.Problem);
        var id = q.Id["system:".Length..];
        // only a machine of the person's own list has a page, and only then is its install read
        if (read.Rows.FirstOrDefault(h => h.Id == id) is not { } machine || (await hosts.Updates(person)).FirstOrDefault(h => h.HostId == id) is not { } host) return Error.NotFound();
        var run = (await SystemUpdates.Latest(c.Sql, [id], c.Ct)).GetValueOrDefault(id);
        if (run is { State: RunStates.Running }) ticker.Watch(c.Caller.UserId);
        host = watch.Apply(host, run, time.GetUtcNow());
        var processes = SystemRunRules.WasOpen(run) || host.Broken ? await hosts.Processes(person, id) : null;
        var program = processes is null ? null : PackagePrograms.Find(processes);
        var sight = processes is null ? ProgramSight.None : PackagePrograms.See(processes);
        var works = sight == ProgramSight.Running;
        if (works && host.Broken) host = host with { Unsettled = true };
        var shown = BoardRules.SystemRow(host with { Name = machine.Name }, run, time.GetUtcNow(), machine.Os);
        // while the run is shown, and nothing new waits, its own packages are the page: table, size, contents stay as they were
        var whole = host;
        if (BoardRules.ShownRun(run, host, time.GetUtcNow()) is { } past)
        {
            whole = host with { Packages = [.. past.Packages.Select(p => p.AsPackage())], Security = past.Packages.Count(p => p.Security), Kernel = past.Packages.Any(p => p.Kernel || p.Kind == PackageKind.Kernel) };
            var size = whole.Packages.Sum(p => (long)p.SizeKb) * 1024;
            shown = shown with { SizeBytes = size > 0 ? size : null, Packages = past.Total, Security = past.Packages.Any(p => p.Security), Restart = past.Restart };
        }
        var filtered = UpdateRules.Filtered([whole], UpdateRules.FilterKey(q.Filter), (q.Search ?? "").Trim())[0];
        if (works) shown = shown with { Startable = false, Broken = false };
        var skipped = SkipRules.IsSkipped(shown, SkipRules.Merge(await Skips.Of(c.Sql, c.Caller.UserId, c.Ct), null));
        return new UpdateDetail(shown, UpdateProblem.None, host.Problem, filtered, UpdateRules.Count([whole]), refresher.Denied(id), host.Kernel || machine.NeedsReboot,
            works || SystemRunRules.MayStillRun(run), sight == ProgramSight.Unknown, skipped, program, whole);
    }
}
