namespace Rechner.Hosts;

/// <summary>The ranges of the curve: the live minute (memory) and three from the table.</summary>
public enum HistoryRange { Live, Hour, Day, Week }

/// <summary>
/// The pure arithmetic of the history: which range asks for what, how rows are folded (the table's 5-minute rows and the buckets of a chart are the same operation), what is old enough to fold or to delete, and the label of a place on the axis.
/// Nothing here reads a clock or a database, so every rule has a plain test.
/// </summary>
public static class SampleMath
{
    /// <summary>Minute rows are kept this long, then folded into 5-minute rows (<see cref="FoldMinutes"/>).</summary>
    public static readonly TimeSpan KeepMinutes = TimeSpan.FromHours(24);

    /// <summary>Everything older than this is deleted.</summary>
    public static readonly TimeSpan KeepAll = TimeSpan.FromDays(7);

    public const int FoldMinutes = 5;

    public static HistoryRange? ParseRange(string? text) => text switch { "live" => HistoryRange.Live, "1h" => HistoryRange.Hour, "24h" => HistoryRange.Day, "7d" => HistoryRange.Week, _ => null };

    public static string RangeKey(HistoryRange range) => range switch { HistoryRange.Hour => "1h", HistoryRange.Day => "24h", HistoryRange.Week => "7d", _ => "live" };

    /// <summary>How far back a range reaches (the live minute is 60 seconds).</summary>
    public static TimeSpan Span(HistoryRange range) => range switch { HistoryRange.Hour => TimeSpan.FromHours(1), HistoryRange.Day => TimeSpan.FromHours(24), HistoryRange.Week => TimeSpan.FromDays(7), _ => TimeSpan.FromMinutes(1) };

    /// <summary>The width of one place on the curve: 60 places for an hour, 144 for a day, 168 for a week (a page stays small, a curve smooth).</summary>
    public static int BucketMinutes(HistoryRange range) => range switch { HistoryRange.Day => 10, HistoryRange.Week => 60, _ => 1 };

    /// <summary>The start of the bucket of <paramref name="minutes"/> minutes (counted from the Unix epoch) that holds <paramref name="at"/>.</summary>
    public static DateTimeOffset FloorTo(DateTimeOffset at, int minutes)
    {
        var width = 60L * minutes;
        return DateTimeOffset.FromUnixTimeSeconds(Math.DivRem(at.ToUnixTimeSeconds(), width, out _) * width);
    }

    /// <summary>The first moment a range shows, on the edge of a bucket.</summary>
    public static DateTimeOffset From(HistoryRange range, DateTimeOffset now) => FloorTo(now - Span(range), BucketMinutes(range));

    /// <summary>Minute rows before this moment are folded. It lies on the edge of a 5-minute row, so no folded row is ever half made.</summary>
    public static DateTimeOffset FoldCutoff(DateTimeOffset now) => FloorTo(now - KeepMinutes, FoldMinutes);

    public static DateTimeOffset DeleteCutoff(DateTimeOffset now) => now - KeepAll;

    /// <summary>The minutes a row weighs: what it really holds, or its step when that is not told.</summary>
    public static int Covered(Sample row) => row.Minutes > 0 ? row.Minutes : row.Step;

    /// <summary>
    /// Folds rows into buckets of <paramref name="minutes"/> minutes, per machine, oldest first. A value is the mean of its rows weighted by the minutes each row covers (a 5-minute row of five minutes counts five times a minute row, one of three minutes three times);
    /// the temperature is the mean of the rows that have one, none when no row has. The step of the result is the widest row or the bucket, whichever is more; its <c>Minutes</c> are the minutes the rows really hold (at most the step), so a partial bucket stays partial when it is folded again.
    /// </summary>
    public static List<Sample> Bucket(IEnumerable<Sample> rows, int minutes)
    {
        var result = new List<Sample>();
        foreach (var group in rows.GroupBy(r => (r.HostId, Start: FloorTo(r.Minute, minutes))).OrderBy(g => g.Key.Start).ThenBy(g => g.Key.HostId, StringComparer.Ordinal))
        {
            double weight = 0, cpu = 0, mem = 0, read = 0, write = 0, input = 0, output = 0, temp = 0, tempWeight = 0;
            var step = minutes;
            foreach (var r in group)
            {
                double w = Covered(r);
                weight += w; cpu += w * r.Cpu; mem += w * r.Mem; read += w * r.DiskRead; write += w * r.DiskWrite; input += w * r.NetIn; output += w * r.NetOut;
                if (r.Temp is { } t) { temp += w * t; tempWeight += w; }
                step = Math.Max(step, r.Step);
            }
            result.Add(new(group.Key.HostId, group.Key.Start, step, cpu / weight, mem / weight, read / weight, write / weight, input / weight, output / weight, tempWeight > 0 ? temp / tempWeight : null, Math.Clamp((int)Math.Round(weight), 1, step)));
        }
        return result;
    }

    /// <summary>
    /// The text of a place on the axis (<paramref name="full"/> false) or of its tip (true), in the person's zone: the clock for an hour and a day, day and clock for a week. German writes the day before the month.
    /// </summary>
    public static string Label(DateTimeOffset at, TimeZoneInfo zone, HistoryRange range, string language, bool full)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var clock = local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (range != HistoryRange.Week && !full) return clock;
        var day = language == "de" ? local.ToString("dd.MM.", System.Globalization.CultureInfo.InvariantCulture) : local.ToString("MM/dd", System.Globalization.CultureInfo.InvariantCulture);
        return day + " " + clock;
    }
}
