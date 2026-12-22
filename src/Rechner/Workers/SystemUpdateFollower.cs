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

    private bool _failing;

    public async Task TickAsync(CancellationToken ct)
    {
        IReadOnlyList<SystemRun> open;
        await using (var tx = await SqlTx.BeginAsync(db, ct)) open = await SystemUpdates.OpenRuns(tx, ct);
        foreach (var run in open) await Follow(run, ct);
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
                judged = host.Broken ? judged with { Step = RunStep.End, State = RunStates.Failed, Code = "repair" } : judged with { Step = RunStep.End, State = RunStates.Done, Code = "ok" };
            else if (time.GetUtcNow() - run.StartedAt > SystemRunRules.Longest) judged = judged with { Step = RunStep.End, State = RunStates.Unknown, Code = "timeout" };
            else judged = judged with { Step = RunStep.Progress };
        }
        if (judged.Step == RunStep.Wait) return;
        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (judged.Step == RunStep.Progress) await SystemUpdates.Progress(tx, run.Id, judged.Done, judged.Total, ct);
        else await SystemUpdates.Finish(tx, run.Id, judged.State, judged.Code, restart, judged.Done, time.GetUtcNow(), ct, held);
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
