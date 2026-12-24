namespace Rechner.Hosts;

/// <summary>The curves under the four numbers: the last hour in places of five minutes over all machines, and the disks by month. Pure.</summary>
public static class OverviewCurves
{
    private const int Step = 5;

    public static OverviewNumbers Of(IReadOnlyList<MachineFacts> machines, DateTimeOffset now)
    {
        var on = machines.Where(m => m.Host.Online && m.Host.Counted).ToList();
        var from = now.AddHours(-1);
        // per machine and place: the mean of its minutes; then over the machines
        var places = on.SelectMany(m => m.History.Recent.Where(r => r.At > from).GroupBy(r => r.At.ToUnixTimeSeconds() / (60 * Step))
                .Select(g => (Place: g.Key, Total: m.Host.MemTotalGb, Cpu: g.Average(r => r.Cpu), Mem: g.Average(r => r.Mem), Net: g.Average(r => r.Net))))
            .GroupBy(x => x.Place).OrderBy(g => g.Key).TakeLast(12).ToList();
        List<NumberCurve> Curve(Func<IGrouping<long, (long Place, double Total, double Cpu, double Mem, double Net)>, double> value) =>
            [.. places.Select(g => new NumberCurve(DateTimeOffset.FromUnixTimeSeconds(g.Key * 60 * Step), Math.Round(value(g), 1)))];

        var months = on.SelectMany(m => m.History.Days.Select(d => (m.Host.Id, Day: d)))
            .GroupBy(x => (x.Day.Day.Year, x.Day.Day.Month)).OrderBy(g => g.Key).TakeLast(12)
            .Select(g =>
            {
                // the last reading of each disk in the month
                var last = g.GroupBy(x => (x.Id, x.Day.Mount)).Select(disk => disk.MaxBy(x => x.Day.Day).Day).ToList();
                var total = last.Sum(d => d.TotalGb);
                return new NumberCurve(new DateTimeOffset(g.Key.Year, g.Key.Month, 1, 0, 0, 0, TimeSpan.Zero), total > 0 ? Math.Round(100 * last.Sum(d => d.UsedGb) / total, 1) : 0);
            }).ToList();
        return new(Curve(g => g.Average(x => x.Cpu)), Curve(g => g.Sum(x => x.Total * x.Mem) / Math.Max(0.1, g.Sum(x => x.Total))), months, Curve(g => g.Sum(x => x.Net)));
    }
}
