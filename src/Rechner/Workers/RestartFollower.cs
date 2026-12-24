using Base.Data;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Follows the open restarts through the agent's own word, also after a restart of Rechner: the rows are in the database. How each ends is <see cref="RestartRules.Judge"/>; a machine that cannot be asked is waited for.
/// A fault is logged once while it lasts and the next round tries again.
/// </summary>
public sealed class RestartFollower(IHostSource source, NpgsqlDataSource db, TimeProvider time, ILogger<RestartFollower> log) : BackgroundService
{
    private bool _failing;

    public async Task TickAsync(CancellationToken ct)
    {
        IReadOnlyList<RestartRun> open;
        await using (var tx = await SqlTx.BeginAsync(db, ct)) open = await RestartLog.OpenRuns(tx, ct);
        foreach (var run in open)
        {
            var person = run.Sub.Length == 0 ? null : run.Sub;
            var reading = await source.ReadRestart(person, run.HostId, ct);
            // the job list is needed only while the agent's note names another job
            var jobs = reading is { Problem: HostProblem.None } && reading.Job != run.Job && !run.IsRepair ? await source.Jobs(person, run.HostId, ct) : null;
            if (RestartRules.Judge(run, reading, jobs, time.GetUtcNow()) is not { } end) continue;
            await using var tx = await SqlTx.BeginAsync(db, ct);
            await RestartLog.Finish(tx, run.Id, end.State, end.Code, time.GetUtcNow(), ct);
            await tx.CommitAsync(ct);
            // what waited before the restart is read anew: a list from before it would keep the need on the pages
            await source.ReadPackages(person, run.HostId);
        }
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
                    if (!_failing) log.LogWarning(e, "The open restarts could not be followed; the next round tries again.");
                    _failing = true;
                }
                await Task.Delay(SystemUpdateFollower.Every, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* the app stops */ }
    }
}
