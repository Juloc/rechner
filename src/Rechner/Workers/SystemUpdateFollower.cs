using Base.Data;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Follows the open installs through the agent's job list, also after a restart of Rechner itself: the rows are in the database. An install is done only when the agent's job ended well and the packages were read anew afterwards;
/// a job the agent no longer knows ends as unknown (<see cref="SystemRunRules.Judge"/>). A fault is logged once while it lasts and the next round tries again.
/// </summary>
public sealed class SystemUpdateFollower(IHostSource source, NpgsqlDataSource db, WaitingCounts counts, TimeProvider time, ILogger<SystemUpdateFollower> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3);

    /// <summary>How often a machine whose last run a later reading may still change is read again.</summary>
    public static readonly TimeSpan ProveEvery = TimeSpan.FromMinutes(1);

    private readonly Dictionary<Guid, DateTimeOffset> _proved = [];
    // the runs whose lock by a package program is logged already
    private readonly HashSet<Guid> _named = [];
    private bool _failing;

    public async Task TickAsync(CancellationToken ct)
    {
        IReadOnlyList<SystemRun> open;
        await using (var tx = await SqlTx.BeginAsync(db, ct)) open = await SystemUpdates.OpenRuns(tx, ct);
        foreach (var run in open) await Follow(run, ct);
        IReadOnlyList<SystemRun> unknown;
        var now = time.GetUtcNow();
        await using (var tx = await SqlTx.BeginAsync(db, ct)) unknown = await SystemUpdates.Unsettled(tx, now - BoardRules.ShowRunFor, ct);
        foreach (var run in unknown)
        {
            if (_proved.TryGetValue(run.Id, out var last) && now - last < (run is { Over: false, IdleSince: not null } ? SystemRunRules.Idle : ProveEvery)) continue;
            _proved[run.Id] = now;
            await Prove(run, ct);
        }
    }

    // What a fresh reading says about a run whose end is open. While the process list shows a package program nothing is concluded. Else: done when the packages show that; over when the list showed none twice, or, when it cannot tell,
    // after the machine was quiet long enough; only then half set up packages mean a repair. A repair verdict the reading disproves is taken back.
    private async Task Prove(SystemRun run, CancellationToken ct)
    {
        var person = run.Sub.Length == 0 ? null : run.Sub;
        if (await source.ReadPackages(person, run.HostId) is not { Problem: HostProblem.None } host) return;
        var processes = await source.Processes(person, run.HostId);
        var sight = PackagePrograms.See(processes);
        // once per lock, only the name of the list: never a command line
        if (PackagePrograms.Find(processes) is not { } program) _named.Remove(run.Id);
        else if (_named.Add(run.Id)) log.LogInformation("A machine stays locked after a run: the package program {Program} runs.", program.Name);
        var now = time.GetUtcNow();
        if (sight != ProgramSight.Running && SystemRunRules.Proven(run, host))
        {
            var restart = (await source.Hosts(person)).Rows.FirstOrDefault(h => h.Id == run.HostId)?.NeedsReboot == true;
            await using var done = await SqlTx.BeginAsync(db, ct);
            await SystemUpdates.Resolve(done, run.Id, restart, run.IsRepair ? 0 : host.Packages.Count, ct);
            await done.CommitAsync(ct);
            counts.Clear();
            return;
        }
        var (state, code, over) = (run.State, run.Code ?? "", run.Over);
        var seen = SystemRunRules.Fingerprint(run, host);
        var since = run.Seen == seen && run.SeenAt is { } at && sight != ProgramSight.Running ? at : now;
        DateTimeOffset? idle = sight == ProgramSight.None ? run.IdleSince ?? now : null;
        if (sight == ProgramSight.Running)
        {
            over = false;
            if (code == "repair") (state, code) = (RunStates.Unknown, "checking");
        }
        else if (state == RunStates.Failed && code == "repair")
        {
            if (!host.Broken && !host.AuditUnknown) code = "failed";
        }
        else if (!over && (now - idle >= SystemRunRules.Idle || sight == ProgramSight.Unknown && now - since >= SystemRunRules.Wait && now - run.EndedAt >= SystemRunRules.Wait))
        {
            over = true;
            // an agent that cannot audit leaves the job's own word about half set up packages standing
            if (host.Broken || code == "checking" && host.AuditUnknown) (state, code) = (RunStates.Failed, "repair");
            else if (code == "checking") (state, code) = (RunStates.Failed, "failed");
        }
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await SystemUpdates.Observe(tx, run.Id, state, code, seen, since, over, idle, ct);
        await tx.CommitAsync(ct);
        if (over != run.Over) counts.Clear();
    }

    private async Task Follow(SystemRun run, CancellationToken ct)
    {
        var person = run.Sub.Length == 0 ? null : run.Sub;
        var judged = SystemRunRules.Judge(run, await source.Jobs(person, run.HostId, ct), time.GetUtcNow());
        var restart = judged.Restart ?? run.Restart;
        var held = 0;
        if (judged.Step == RunStep.ReadAgain)
        {
            var host = await source.ReadPackages(person, run.HostId);
            held = host is { Problem: HostProblem.None } && !run.IsRepair ? host.Packages.Count : 0;
            if (host is { Problem: HostProblem.None })
                judged = host.Broken ? judged with { Step = RunStep.End, State = RunStates.Unknown, Code = "checking" } : judged with { Step = RunStep.End, State = RunStates.Done, Code = "ok" };
            else if (time.GetUtcNow() - run.StartedAt > SystemRunRules.Longest) judged = judged with { Step = RunStep.End, State = RunStates.Unknown, Code = "timeout" };
            else judged = judged with { Step = RunStep.Progress };
        }
        if (judged.Step == RunStep.Wait) return;
        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (judged.Step == RunStep.Progress) await SystemUpdates.Progress(tx, run.Id, judged.Done, judged.Total, ct);
        else await SystemUpdates.Finish(tx, run.Id, judged.State, judged.Code, restart, judged.Done, SystemRunRules.Ended(run, judged.EndedAt, time.GetUtcNow()), ct, held);
        await tx.CommitAsync(ct);
        if (judged.Step == RunStep.End) counts.Clear();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await TickAsync(stoppingToken); _failing = false; }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    if (!_failing) log.LogWarning(e, "The open installs could not be followed; the next round tries again.");
                    _failing = true;
                }
                await Task.Delay(Every, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* the app stops */ }
    }
}
