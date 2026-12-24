using Base.Data;

namespace Rechner.Hosts;

/// <summary>
/// What is remembered of every machine, read from <c>samples</c> and <c>disk_days</c> once a minute by the <see cref="Sampler"/> (a page asks nothing of its own, PERF-01): the last hour, the share of the last 7 days it answered in,
/// and its disks by day.
/// </summary>
public sealed class MachineMemory
{
    private volatile IReadOnlyDictionary<string, MachineHistory> _all = new Dictionary<string, MachineHistory>();

    public MachineHistory Of(string hostId) => _all.TryGetValue(hostId, out var h) ? h : MachineHistory.Empty;

    public async Task Read(SqlTx tx, DateTimeOffset now, CancellationToken ct)
    {
        var recent = (await tx.QueryAsync("select host_id, minute, cpu, mem, temp, net_in + net_out from samples where minute >= $1 and step = 1 order by minute",
            r => (Host: r.GetString(0), Moment: new Moment(r.GetFieldValue<DateTimeOffset>(1), r.GetDouble(2), r.GetDouble(3), r.IsDBNull(4) ? null : r.GetDouble(4), r.GetDouble(5))), ct, now.AddHours(-1).ToUniversalTime()))
            .ToLookup(x => x.Host, x => x.Moment);
        var seen = await tx.QueryAsync("select host_id, min(minute), max(minute), sum(step) from samples where minute >= $1 group by host_id",
            r => (Host: r.GetString(0), First: r.GetFieldValue<DateTimeOffset>(1), Last: r.GetFieldValue<DateTimeOffset>(2), Minutes: r.GetInt64(3)), ct, (now - NeedsRules.Seen).ToUniversalTime());
        var days = (await tx.QueryAsync("select host_id, mount, day, used_gb, total_gb from disk_days where day >= $1 order by day",
            r => (Host: r.GetString(0), Day: new DiskDay(r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetDouble(3), r.GetDouble(4))), ct, DateOnly.FromDateTime(now.UtcDateTime).AddDays(-400)))
            .ToLookup(x => x.Host, x => x.Day);
        var all = seen.ToDictionary(s => s.Host, s => new MachineHistory([.. recent[s.Host]], s.First, s.Last,
            Math.Min(1, s.Minutes / Math.Max(1, (s.Last - s.First).TotalMinutes + 1)), [.. days[s.Host]]), StringComparer.Ordinal);
        foreach (var host in days.Select(g => g.Key).Where(k => !all.ContainsKey(k))) all[host] = MachineHistory.Empty with { Days = [.. days[host]] };
        _all = all;
    }
}
