using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

// stopgap: belongs in base (CODE-07). The tiles of the first page and of the performance page: a label over a big value over a line, the performance tile with the last minute as a line. They write classes of the kit and
// of Assets/app.css only (no style, no colour value, COLOR-01).

/// <summary>One tile of the status row: its label, a big value, a line under it, a tone for what is off ("d" danger, "w" warn) and where it leads.</summary>
public readonly record struct StatTile(string LabelKey, IComponent Value, IComponent Sub, string Tone = "", string? Href = null);

/// <summary>The row of five tiles over the first page ("How is it going"): numbers first, each a link to the page that lists what it counts. The kit's <see cref="NumberStrip"/> holds four at most, so it is a part of its own here.</summary>
public sealed class StatTiles(string labelKey, params StatTile[] tiles) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stat-tiles"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, labelKey);
        foreach (var t in tiles)
        {
            h.Open(t.Href is null ? Tag.Div : Tag.A); h.Class("stat-tile"u8); if (t.Tone.Length > 0) h.Class(t.Tone);
            if (t.Href is not null) h.Set(Attr.Href, t.Href);
            h.Open(Tag.Span); h.Class("k"u8); h.T(t.LabelKey); h.Close(Tag.Span);
            h.Open(Tag.B); t.Value.Write(ref h); h.Close(Tag.B);
            h.Open(Tag.Span); h.Class("k"u8); t.Sub.Write(ref h); h.Close(Tag.Span);
            h.Close(t.Href is null ? Tag.Div : Tag.A);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>The words of a performance tile and of its big view: one place for the title, the value and the line under it, so the tile and the big view say the same.</summary>
public static class MetricWords
{
    public static void Title(ref Html h, PerfTile t)
    {
        h.T("perf." + t.Metric.ToString().ToLowerInvariant());
        if (t.Device is not null) { h.Text(" "); h.Text(t.Device); }
    }

    public static string Value(ref Html h, PerfTile t) => t.Metric switch
    {
        Metric.Cpu => Fmt.Percent(ref h, t.Value),
        Metric.Memory => Fmt.Gb(ref h, t.Value) + " GB",
        Metric.Temperature => Fmt.Number(ref h, t.Value, 0) + " °C",
        Metric.Disk when t.Value < 0 => "–",          // the machine does not tell how fast the disk works
        _ => Fmt.Mbs(ref h, t.Value),
    };

    public static void Sub(ref Html h, PerfTile t, HostSummary host)
    {
        switch (t.Metric)
        {
            case Metric.Cpu when t.A <= 0: h.T("perf.cpu_sub_plain", "cores", host.Cores.ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            case Metric.Cpu: h.T("perf.cpu_sub", ("cores", host.Cores.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("ghz", Fmt.Number(ref h, t.A, 1))); break;
            case Metric.Memory: h.T("perf.memory_sub", ("total", Fmt.Gb(ref h, t.A)), ("pct", Fmt.Number(ref h, 100 * t.Value / Math.Max(t.A, 1), 0))); break;
            case Metric.Disk: h.T("perf.disk_sub", ("pct", Fmt.Number(ref h, t.A, 0))); break;
            case Metric.Network: h.T("perf.network_sub", ("down", Fmt.Number(ref h, t.A, 1)), ("up", Fmt.Number(ref h, t.B, 1))); break;
            case Metric.Temperature when t.A <= 0: h.T("perf.temperature_sub_plain"); break;
            default: h.T("perf.temperature_sub", ("rpm", Fmt.Number(ref h, t.A, 0))); break;
        }
    }
}

/// <summary>The six tiles of the performance page: each a link to its own big view (<c>?tile=</c>, works without script), the chosen one marked, with the last minute as a small line. The state is the tone, never colour alone: the line under it says why.</summary>
public sealed class PerfTiles(PerformanceData data, string chosen, string path) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("rk-tiles"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "perf.tiles");
        foreach (var t in data.Tiles)
        {
            h.Open(Tag.A); h.Class("rk-tile"u8); if (t.Id == chosen) { h.Class("on"u8); h.Set(Attr.AriaCurrent, "true"); } if (t.Warn) h.Class("w"u8);
            h.Set(Attr.Href, path + "?host=" + data.Host.Id + "&tile=" + t.Id);
            h.Open(Tag.Span); h.Class("rm"u8); MetricWords.Title(ref h, t); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(MetricWords.Value(ref h, t)); h.Close(Tag.B);
            h.Open(Tag.Span); h.Class("rm"u8); MetricWords.Sub(ref h, t, data.Host); h.Close(Tag.Span);
            new Spark(t.Series) { Tone = t.Warn ? "warn" : "", LabelKey = "perf.last_minute", Min = t.Metric == Metric.Temperature ? null : 0 }.Write(ref h);
            h.Close(Tag.A);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>The facts beside the big chart: label over value, the two main ones big.</summary>
public sealed class FactGrid(IReadOnlyList<Fact> facts) : IComponent
{
    private static string Say(ref Html h, Fact f) => f.Kind switch
    {
        FactKind.Percent => Fmt.Percent(ref h, f.A),
        FactKind.Ghz => Fmt.Number(ref h, f.A, 1) + " GHz",
        FactKind.Count => Fmt.Number(ref h, f.A, 0),
        FactKind.Gb => Fmt.Gb(ref h, f.A) + " GB",
        FactKind.Mbs => Fmt.Mbs(ref h, f.A),
        FactKind.Celsius => Fmt.Number(ref h, f.A, 0) + " °C",
        FactKind.Rpm => Fmt.Number(ref h, f.A, 0) + " U/min",
        FactKind.Triple => Fmt.Number(ref h, f.A, 1) + " · " + Fmt.Number(ref h, f.B, 1) + " · " + Fmt.Number(ref h, f.C, 1),
        FactKind.MemPair => Fmt.Gb(ref h, f.A) + " / " + Fmt.Gb(ref h, f.B) + " GB",
        _ => Fmt.Number(ref h, f.A, 0),
    };

    public void Write(ref Html h)
    {
        h.Open(Tag.Dl); h.Class("rk-facts"u8);
        foreach (var f in facts)
        {
            h.Open(Tag.Div); if (f.Big) h.Class("big"u8);
            h.Open(Tag.Dt); h.T(f.Key); h.Close(Tag.Dt);
            h.Open(Tag.Dd);
            if (f.Kind == FactKind.Days) h.T("uptime.d", "n", Fmt.Number(ref h, f.A, 0)); else h.Text(Say(ref h, f));
            h.Close(Tag.Dd);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Dl);
    }
}

/// <summary>The cores: one small card each with its number, its load and its last minute.</summary>
public sealed class CoreGrid(IReadOnlyList<CoreLoad> cores) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("rk-cores"u8); h.Set(Attr.Role, "list");
        foreach (var c in cores)
        {
            h.Open(Tag.Div); h.Class("rk-core"u8); h.Set(Attr.Role, "listitem");
            h.Open(Tag.Span); h.Open(Tag.Span); h.T("perf.core", "n", c.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span); h.Open(Tag.B); h.Text(Fmt.Percent(ref h, c.Percent)); h.Close(Tag.B); h.Close(Tag.Span);
            new Spark(c.Series) { Tone = c.Percent >= 90 ? "warn" : "", Min = 0 }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    }
}
