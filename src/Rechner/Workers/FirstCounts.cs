using Base.Data;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Counts once after the start what waits for each person, as the updates page does, so the badge of the menu is right before anybody opened that page: until then the update source holds nothing.
/// A person whose list cannot be read (JulOS away, no right) is asked again in the next round, at most <see cref="Tries"/> times. <see cref="TickAsync"/> is public so a test runs one round.
/// </summary>
public sealed class FirstCounts(IHostSource hosts, IUpdateSource updates, IHubPerson people, NpgsqlDataSource db, WaitingCounts counts, BrokenWatch watch, TimeProvider time, ILogger<FirstCounts> log) : BackgroundService
{
    public const int Tries = 10;
    private readonly Dictionary<string, int> _tried = [];

    public async Task TickAsync(CancellationToken ct)
    {
        // with nobody from JulOS (development, made-up machines) the sources are asked for no person, like the sampler does
        var users = (await people.Users(ct)).Select(u => (u.User, Person: (string?)u.Sub)).ToList();
        if (users.Count == 0) users.Add((Guid.Empty, null));
        foreach (var (user, person) in users)
        {
            var key = person ?? "";
            if (counts.Read(person) || _tried.GetValueOrDefault(key) >= Tries) continue;
            _tried[key] = _tried.GetValueOrDefault(key) + 1;
            var machines = await hosts.UpdateHosts(person);
            if (machines.Problem != HostProblem.None) continue;
            var packages = await hosts.Updates(person);
            var list = await updates.List(person, ct);
            if (list.Problem != UpdateProblem.None) continue;
            await using var sql = await SqlTx.BeginAsync(db, ct);
            var batch = sql.Batch();
            var latest = SystemUpdates.Latest(batch, [.. machines.Rows.Select(h => h.Id)]);
            var own = Skips.Of(batch, user);
            await batch.RunAsync(ct);
            var now = time.GetUtcNow();
            var runs = latest.Items.ToDictionary(r => r.HostId, StringComparer.Ordinal);
            var (groups, _) = BoardRules.Group(machines.Rows, [.. packages.Select(p => watch.Apply(p, runs.GetValueOrDefault(p.HostId), now))], list.Items, null, runs, null, now);
            var (shown, skipped) = SkipRules.Apply(groups, SkipRules.Merge(own.Items, list.Skipped));
            var waiting = shown.SelectMany(g => g.Rows).Where(r => r.Open).ToList();
            // the page may have been opened meanwhile: its own reading stands
            if (!counts.Read(person)) counts.Set(person, waiting.Count, waiting.Any(r => r.Security), skipped.Count(r => r.State == UpdateStates.Ready));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await TickAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The number of waiting updates could not be counted; the next round tries again."); }
                await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* the app stops */ }
    }
}
