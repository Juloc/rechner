using Base.Data;
using Npgsql;

namespace Rechner.Hosts;

/// <summary>
/// Reads every online machine of every person (the union, each machine once) from the <see cref="IHostSource"/> and keeps the history of the curves: a machine somebody looks at on Performance (<see cref="ViewTracker"/>) every 5 seconds, every other one every minute.
/// The readings of the minute in progress stay in memory per machine; when the minute is over their mean is written as one row of <c>samples</c>. Once an hour (and at the start) rows older than 24 hours are folded
/// into 5-minute rows and rows older than 7 days are deleted (<see cref="SampleLog.Maintain"/>). A fault is logged and the next round tries again; nothing here is ever fatal.
/// <see cref="TickAsync"/> and <see cref="MaintainAsync"/> are public so a test runs one round at a time it chooses.
/// </summary>
public sealed class Sampler(IHostSource source, IHubPerson people, NpgsqlDataSource db, ViewTracker view, TimeProvider time, ILogger<Sampler> log, MachineMemory memory) : BackgroundService
{
    public static readonly TimeSpan Fast = TimeSpan.FromSeconds(5), Slow = TimeSpan.FromMinutes(1), Upkeep = TimeSpan.FromHours(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, (long Minute, List<Sample> Readings)> _live = [];
    private readonly Dictionary<string, long> _asked = [];      // the minute a machine was last read in
    private long _read = -1, _diskHour = -1;
    // per person and machine (a person's readings are their own): the minute the services were last asked for, and whether one had failed then
    private readonly Dictionary<(string Person, string Host), (long Minute, bool Failed)> _services = [];

    /// <summary>How often the services of every online machine are read; a machine where one has failed is read every minute.</summary>
    public const int ServiceMinutes = 10;

    /// <summary>The readings of the minute in progress of one machine (a copy), oldest first; empty when there are none.</summary>
    public IReadOnlyList<Sample> LiveMinute(string hostId)
    {
        lock (_gate) return _live.TryGetValue(hostId, out var cur) ? [.. cur.Readings] : [];
    }

    /// <summary>One round at <paramref name="now"/>: finishes the minutes that are over (one row each) and takes a reading of every online machine into the minute in progress. Returns how many rows it wrote.</summary>
    public async Task<int> TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        var minute = now.ToUnixTimeSeconds() / 60;
        var readings = new List<Sample>();
        var seen = new HashSet<string>();
        var disks = new Dictionary<string, IReadOnlyList<DiskUse>>();
        var services = new List<(string? Person, string Host)>();
        // the union of the machines of every person that signed in through JulOS: a machine two people have is read once, with the first person whose list holds it. With nobody (development, made-up machines) the source is asked for no person.
        var subs = await people.All(ct);
        foreach (var person in subs.Count == 0 ? new string?[] { null } : subs.Cast<string?>())
            foreach (var host in (await source.HostsFor(person, "")).Rows.Where(h => h.Online))
            {
                var due = !_services.TryGetValue((person ?? "", host.Id), out var was) || minute - was.Minute >= (was.Failed ? 1 : ServiceMinutes);
                if (due) services.Add((person, host.Id));
                if (!seen.Add(host.Id)) continue;
                if (host.Disks.Count > 0) disks[host.Id] = host.Disks;
                // while the rounds are fast for a watched machine, the others are read once a minute, as without anybody looking
                if (view.Looking && !view.Watched(host.Id) && _asked.GetValueOrDefault(host.Id, -1) == minute) continue;
                _asked[host.Id] = minute;
                if (await source.Sample(person, host.Id) is { } reading) readings.Add(reading with { Minute = SampleMath.FloorTo(now, 1) });
            }

        // beside each other, so one slow machine does not hold the others up; one that cannot say its services answers with a problem and nothing is listed for it
        foreach (var read in services) _services[(read.Person ?? "", read.Host)] = (minute, false);
        await Task.WhenAll(services.Select(async read =>
        {
            var reading = await source.Services(read.Person, read.Host);
            if (reading.Rows.Any(s => s.State == ServiceState.Fail))
                lock (_gate) _services[(read.Person ?? "", read.Host)] = (minute, true);
        }));

        List<Sample> done = [];
        lock (_gate)
        {
            // a minute that is over is finished whether or not its machine still answers
            foreach (var (id, cur) in _live.Where(e => e.Value.Minute != minute).ToList())
            {
                done.AddRange(SampleMath.Bucket(cur.Readings, 1));
                _live.Remove(id);
            }
            foreach (var reading in readings)
            {
                if (!_live.TryGetValue(reading.HostId, out var cur)) _live[reading.HostId] = cur = (minute, []);
                cur.Readings.Add(reading);
            }
        }
        // how full each disk is, once an hour (the last of a day stays)
        var hour = now.ToUnixTimeSeconds() / 3600;
        var writeDisks = hour != _diskHour && disks.Count > 0;
        if (done.Count == 0 && !writeDisks && minute == _read) return 0;
        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (done.Count > 0) await SampleLog.Write(tx, done, ct);
        if (writeDisks)
        {
            var day = DateOnly.FromDateTime(now.UtcDateTime);
            foreach (var (id, list) in disks)
                foreach (var disk in list) await NeedStore.WriteDay(tx, id, day, disk, ct);
            _diskHour = hour;
        }
        await memory.Read(tx, now, ct);
        await tx.CommitAsync(ct);
        _read = minute;
        return done.Count;
    }

    /// <summary>Folds and cleans (see the class). Returns how many minute rows were folded and how many rows deleted.</summary>
    public async Task<(int Folded, int Deleted)> MaintainAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        var result = await SampleLog.Maintain(tx, now, ct);
        await NeedStore.Forget(tx, DateOnly.FromDateTime(now.UtcDateTime).AddDays(-400), ct);
        await tx.CommitAsync(ct);
        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastUpkeep = DateTimeOffset.MinValue;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = time.GetUtcNow();
                try
                {
                    await TickAsync(now, stoppingToken);
                    if (now - lastUpkeep >= Upkeep) { await MaintainAsync(now, stoppingToken); lastUpkeep = now; }
                }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The history of the curves could not be updated; the next round tries again."); }
                await Task.Delay(view.Looking ? Fast : Slow, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* the app stops */ }
    }
}
