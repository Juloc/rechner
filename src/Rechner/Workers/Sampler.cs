using Base.Data;
using Npgsql;

namespace Rechner.Hosts;

/// <summary>
/// Reads every online machine of every person (the union, each machine once) from the <see cref="IHostSource"/> and keeps the history of the curves: every 5 seconds while somebody looks at Performance (<see cref="ViewTracker"/>), else every minute.
/// The readings of the minute in progress stay in memory per machine; when the minute is over their mean is written as one row of <c>samples</c>. Once an hour (and at the start) rows older than 24 hours are folded
/// into 5-minute rows and rows older than 7 days are deleted (<see cref="SampleLog.Maintain"/>). A fault is logged and the next round tries again; nothing here is ever fatal.
/// <see cref="TickAsync"/> and <see cref="MaintainAsync"/> are public so a test runs one round at a time it chooses.
/// </summary>
public sealed class Sampler(IHostSource source, IHubPerson people, NpgsqlDataSource db, ViewTracker view, TimeProvider time, ILogger<Sampler> log) : BackgroundService
{
    public static readonly TimeSpan Fast = TimeSpan.FromSeconds(5), Slow = TimeSpan.FromMinutes(1), Upkeep = TimeSpan.FromHours(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, (long Minute, List<Sample> Readings)> _live = [];

    /// <summary>Finished minutes that are not in the table yet. A row leaves the list only after its write is committed, so a failed write is tried again by the next round.</summary>
    private readonly List<Sample> _pending = [];

    /// <summary>The most rows kept while the table cannot be written (about a day of 20 machines); beyond it the oldest are dropped and logged.</summary>
    public const int PendingLimit = 30_000;

    /// <summary>How many finished rows wait for a write (a test reads it).</summary>
    public int Pending { get { lock (_gate) return _pending.Count; } }

    /// <summary>The readings of the minute in progress of one machine (a copy), oldest first; empty when there are none.</summary>
    public IReadOnlyList<Sample> LiveMinute(string hostId)
    {
        lock (_gate) return _live.TryGetValue(hostId, out var cur) ? [.. cur.Readings] : [];
    }

    /// <summary>
    /// How long to wait from <paramref name="now"/> for the next edge of <paramref name="interval"/> (edges are multiples of it counted from tick 0 of <c>UtcTicks</c>), so a round that took long does not push the next one back and no minute is skipped. On an edge it is the whole interval.
    /// A wait can wake a little before its edge; when less than <see cref="EdgeSlack"/> is left, that edge counts as reached and the next one is meant, so one edge never gives two rounds.
    /// </summary>
    public static TimeSpan UntilEdge(DateTimeOffset now, TimeSpan interval)
    {
        var rest = TimeSpan.FromTicks(interval.Ticks - now.UtcTicks % interval.Ticks);
        return rest < EdgeSlack ? rest + interval : rest;
    }

    public static readonly TimeSpan EdgeSlack = TimeSpan.FromMilliseconds(50);

    /// <summary>One round at <paramref name="now"/>: finishes the minutes that are over (one row each) and takes a reading of every online machine into the minute in progress. Returns how many rows it wrote.</summary>
    public async Task<int> TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        var minute = now.ToUnixTimeSeconds() / 60;
        var readings = new List<Sample>();
        var seen = new HashSet<string>();
        // the union of the machines of every person that signed in through JulOS: a machine two people have is read once, with the first person whose list holds it. With nobody (development, made-up machines) the source is asked for no person.
        var subs = await people.All(ct);
        foreach (var person in subs.Count == 0 ? new string?[] { null } : subs.Cast<string?>())
            foreach (var host in (await source.Hosts(person)).Rows.Where(h => h.Online))
                if (seen.Add(host.Id) && await source.Sample(person, host.Id) is { } reading) readings.Add(reading with { Minute = SampleMath.FloorTo(now, 1) });

        lock (_gate)
        {
            // a minute that is over is finished whether or not its machine still answers
            foreach (var (id, cur) in _live.Where(e => e.Value.Minute != minute).ToList())
            {
                _pending.AddRange(SampleMath.Bucket(cur.Readings, 1));
                _live.Remove(id);
            }
            foreach (var reading in readings)
            {
                if (!_live.TryGetValue(reading.HostId, out var cur)) _live[reading.HostId] = cur = (minute, []);
                cur.Readings.Add(reading);
            }
        }
        return await WritePendingAsync(ct);
    }

    /// <summary>Writes every finished minute that is not in the table yet, in one transaction, and forgets them only after the commit. Returns how many rows it wrote.</summary>
    private async Task<int> WritePendingAsync(CancellationToken ct)
    {
        Sample[] batch;
        lock (_gate)
        {
            if (_pending.Count > PendingLimit)
            {
                log.LogWarning("The history is {Count} rows behind; the oldest {Dropped} are dropped.", _pending.Count, _pending.Count - PendingLimit);
                _pending.RemoveRange(0, _pending.Count - PendingLimit);
            }
            batch = [.. _pending];
        }
        if (batch.Length == 0) return 0;
        // one row of a machine and minute per statement: when a clock step made a minute twice, the later one wins (the table would refuse the batch otherwise)
        var rows = batch.GroupBy(r => (r.HostId, r.Minute)).Select(g => g.Last()).ToArray();
        try
        {
            await using var tx = await SqlTx.BeginAsync(db, ct);
            await SampleLog.Write(tx, rows, ct);
            await tx.CommitAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState is { Length: >= 2 } state && state[..2] is "21" or "22" or "23")
        {
            // the database refuses what is in the batch, not the moment: trying again would block every later minute for good
            log.LogWarning(e, "The database refused {Count} finished minutes ({State}); they are dropped.", batch.Length, e.SqlState);
            lock (_gate) _pending.RemoveRange(0, Math.Min(batch.Length, _pending.Count));
            return 0;
        }
        lock (_gate) _pending.RemoveRange(0, Math.Min(batch.Length, _pending.Count));      // rows are only added at the end, so the first ones are the ones written
        return rows.Length;
    }

    /// <summary>Finishes the minute in progress now, whatever the clock says, and writes it with every minute still waiting. Used when the app stops, so the readings of the last minute are not lost. Returns how many rows it wrote.</summary>
    public async Task<int> FlushAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            foreach (var cur in _live.Values) _pending.AddRange(SampleMath.Bucket(cur.Readings, 1));
            _live.Clear();
        }
        return await WritePendingAsync(ct);
    }

    /// <summary>Folds and cleans (see the class). Returns how many minute rows were folded and how many rows deleted.</summary>
    public async Task<(int Folded, int Deleted)> MaintainAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        var result = await SampleLog.Maintain(tx, now, ct);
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
                // a failed round must not stop the upkeep, nor a failed upkeep the rounds: each has its own try
                try { await TickAsync(now, stoppingToken); }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested) { log.LogWarning(e, "The history of the curves could not be updated; the next round tries again."); }
                if (now - lastUpkeep >= Upkeep)
                {
                    try { await MaintainAsync(now, stoppingToken); lastUpkeep = now; }
                    catch (Exception e) when (!stoppingToken.IsCancellationRequested) { log.LogWarning(e, "The history of the curves could not be folded; the next round tries again."); }
                }
                await view.WaitAsync(UntilEdge(time.GetUtcNow(), view.Looking ? Fast : Slow), stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* the app stops */ }
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await FlushAsync(limit.Token);
        }
        catch (Exception e) { log.LogWarning(e, "The last minute of the history could not be written when the app stopped."); }
    }
}
