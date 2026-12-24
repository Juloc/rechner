using Base.Core;
using Base.Data;
using Base.Service;

namespace Rechner.Hosts;

/// <param name="Host">The id of a machine (an unknown one is the first that is on).</param>
/// <param name="Range">live, 1h, 24h or 7d (anything else is live).</param>
public sealed record PerformanceQuery(string? Host, string? Range = null, bool Alone = false);

/// <param name="History">The curve of the range from the table, one row per place of the chart, oldest first; null for Live or a machine that is off.</param>
public sealed record PerformanceView(Machines Machines, PerformanceData? Data, IReadOnlyList<Sample>? History = null);

/// <summary>
/// The tiles, the cores and the biggest consumers of one machine, and for a range of an hour or more its history from the table. Asking it also tells the sampler that somebody looks at this machine (every 5 seconds from now on).
/// The machines are the asking person's own, as JulOS assigns them (DATA-03, docs/DECISIONS.md): the history is read only for the machine of that person's list, never for an id from the address alone.
/// </summary>
[NoTool("the performance page's numbers; no tool in V1")]
public sealed class ReadPerformance(IHostSource source, IHubPerson people, ViewTracker view, TimeProvider time) : Service<PerformanceQuery, PerformanceView>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override Error? Validate(PerformanceQuery input)
    {
        var v = new Validator();
        v.OptionalText("host", input.Host, 40);
        v.OptionalText("range", input.Range, 10);
        return v.Error;
    }

    protected override async ValueTask<Result<PerformanceView>> Run(Call<PerformanceQuery> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = c.In.Alone ? await source.HostsFor(person, c.In.Host ?? "") : await source.Hosts(person);
        if (read.Problem != HostProblem.None) return new PerformanceView(new([], null, read.Problem), null);
        var hosts = read.Rows;
        var host = MachineChoice.Pick(hosts, c.In.Host);
        if (host.Problem != HostProblem.None) return new PerformanceView(new(hosts, host, host.Problem), null);
        if (c.In.Alone && c.In.Host is { Length: > 0 } wanted && host.Id != wanted) return new PerformanceView(new(hosts, host), null);
        view.Touch(host.Id);
        var data = await source.Performance(person, host.Id);
        var range = SampleMath.ParseRange(c.In.Range) ?? HistoryRange.Live;
        if (data is null) return new PerformanceView(new(hosts, host, HostProblem.Unreadable), null);
        if (range == HistoryRange.Live || !host.Online) return new PerformanceView(new(hosts, host), data);
        var from = SampleMath.From(range, time.GetUtcNow());
        var rows = await c.Sql.QueryAsync($"select {SampleLog.ReadColumns} from samples where host_id = $1 and minute >= $2 order by minute", SampleLog.Read, c.Ct, host.Id, from.UtcDateTime);
        return new PerformanceView(new(hosts, host), data, SampleMath.Bucket(rows, SampleMath.BucketMinutes(range)));
    }
}
