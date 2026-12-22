using System.Collections.Concurrent;
using Base.Data;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Keeps every machine's package lists fresh: once an hour every online machine of every person (the union, as the sampler reads it) whose lists are older than a day, or of unknown age, is asked for a refresh, one after the other,
/// never while an install of ours runs there. A machine that does not allow it is not asked again for a day, and the pages say so (<see cref="Denied"/>). An agent that says nothing about the age of its lists is left alone.
/// </summary>
public sealed class ListRefresher(IHostSource source, IUpdateSource updates, IHubPerson people, NpgsqlDataSource db, MachineLocks locks, TimeProvider time, ILogger<ListRefresher> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(1), DeniedFor = TimeSpan.FromHours(24), FirstAfter = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _denied = new();
    private readonly HashSet<string> _logged = [];

    /// <summary>Whether this machine refused a refresh within the last day.</summary>
    public bool Denied(string hostId) => _denied.TryGetValue(hostId, out var until) && until > time.GetUtcNow();

    /// <summary>The person asked: every online machine of theirs now, whatever the age of its lists, one after the other and by the same rules as the hourly round.</summary>
    public async Task RefreshAll(string? person, CancellationToken ct)
    {
        var online = (await source.Hosts(person)).Rows.Where(h => h.Online).Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
        // only a machine whose packages can be read at all
        foreach (var host in (await source.Updates(person)).Where(u => online.Contains(u.HostId) && u.Problem == HostProblem.None && !Denied(u.HostId)))
            await RefreshOne(person, host.HostId, ct);
    }

    private async Task RefreshOne(string? person, string hostId, CancellationToken ct)
    {
        using var mine = await locks.TryEnter(hostId, TimeSpan.Zero, ct);
        if (mine is not null && !await Installing(hostId, ct)) await Refresh(person, hostId, ct);
    }

    public async Task TickAsync(CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var subs = await people.All(ct);
        foreach (var person in subs.Count == 0 ? new string?[] { null } : subs.Cast<string?>())
        {
            await updates.List(person, ct);             // keeps the badge's count of apps and agents warm
            var online = (await source.Hosts(person)).Rows.Where(h => h.Online).Select(h => h.Id).Where(id => !seen.Contains(id)).ToHashSet(StringComparer.Ordinal);
            if (online.Count == 0) continue;
            foreach (var host in (await source.Updates(person)).Where(u => online.Contains(u.HostId)))
            {
                seen.Add(host.HostId);
                if (Due(host) && !Denied(host.HostId)) await RefreshOne(person, host.HostId, ct);
            }
        }
    }

    private static bool Due(HostUpdates h) => h is { Problem: HostProblem.None, ListsTold: true } && (h.ListsAge is null || h.ListsAge > HostUpdates.RefreshAfter);

    private async Task<bool> Installing(string hostId, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        return (await SystemUpdates.Latest(tx, [hostId], ct)).GetValueOrDefault(hostId) is { State: RunStates.Running };
    }

    private async Task Refresh(string? person, string hostId, CancellationToken ct)
    {
        var result = await source.RefreshLists(person, hostId, ct);
        if (result == OrderResult.NotPermitted) _denied[hostId] = time.GetUtcNow() + DeniedFor;
        // a word once while it lasts, never a name or an address
        if (result is OrderResult.Taken or OrderResult.Pending) _logged.Remove(hostId);
        else if (_logged.Add(hostId)) log.LogWarning("Package lists of a machine could not be refreshed: {Result}", result);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failing = false;
        try
        {
            await Task.Delay(FirstAfter, time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await TickAsync(stoppingToken); failing = false; }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    if (!failing) log.LogWarning(e, "The package lists could not be refreshed; the next round tries again.");
                    failing = true;
                }
                await Task.Delay(Every, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* the app stops */ }
    }
}
