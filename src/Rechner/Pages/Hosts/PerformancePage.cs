using System.Globalization;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>
/// The performance of one machine (decisions 1 and 2 of the owner, 10 December): tiles for everything at a glance, a click on a tile shows it big (the curve with its facts), under it the cores and the biggest consumers. The curve has the ranges Live, 1 hour,
/// 24 hours and 7 days; slice 1 has only the live minute, the other ranges say so in one sentence (UI-RULES D6) until the history is kept (slice 2).
/// </summary>
[Page("/leistung", RechnerPermissions.Read)]
public sealed class PerformancePage(ReadPerformance read) : Page
{
    private static readonly string[] Ranges = ["live", "1h", "24h", "7d"];

    private PerformanceView _view = null!;
    private string _tile = "cpu", _range = "live";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new PerformanceQuery(c.Query("host")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var tile = c.Query("tile");
        _tile = _view.Data.Tiles.Any(t => t.Id == tile) ? tile! : "cpu";
        var range = c.Query("range");
        _range = Array.IndexOf(Ranges, range) >= 0 ? range! : "live";
    }

    private string Address(string tile, string range) => "/leistung?host=" + _view.Data.Host.Id + "&tile=" + tile + (range == "live" ? "" : "&range=" + range);

    private IComponent Big(PerfTile tile)
    {
        var n = tile.Series.Count;
        IComponent body;
        if (_range != "live")
            body = new El(Tag.P, new T("perf.history_later")).Class("muted").Class("rk-later");
        else
        {
            var points = tile.Series.Select((v, i) => new ChartPoint(i == n - 1 ? "now" : "-" + (n - 1 - i) + " s", [v])).ToArray();
            body = new El(Tag.Div,
                new Chart("perf-big", [ChartSeries.Keyed("perf." + tile.Metric.ToString().ToLowerInvariant(), 0)], points) { Height = 220, Format = null },
                new FactGrid(_view.Data.Facts.GetValueOrDefault(tile.Id, []))).Class("rk-big");
        }
        var cap = new Capsule("perf.range",
            new NavLink(Address(tile.Id, "live"), "perf.r_live", _range == "live"), new NavLink(Address(tile.Id, "1h"), "perf.r_1h", _range == "1h"),
            new NavLink(Address(tile.Id, "24h"), "perf.r_24h", _range == "24h"), new NavLink(Address(tile.Id, "7d"), "perf.r_7d", _range == "7d"));
        return new Card(null, new El(Tag.Div, new El(Tag.H2, new Markup((ref Html h) => { MetricWords.Title(ref h, tile); h.Text(" · "); h.T("perf.big_" + tile.Metric.ToString().ToLowerInvariant()); })).Class("ct"), cap).Class("rk-head"), body);
    }

    private IComponent Consumers()
    {
        var top = _view.Data.Top;
        var host = _view.Data.Host.Id;
        IComponent list = top.Count == 0 ? new El(Tag.P, new T("perf.no_consumers")).Class("muted")
            : new El(Tag.Ul, top.Select(p => (IComponent)new El(Tag.Li,
                new El(Tag.A, new Text(p.Name)).Set(Attr.Href, "/prozesse?host=" + host + "&f=all&q=" + Uri.EscapeDataString(p.Name)),
                new Meter(Math.Min(p.Cpu, 100), 100) { Bare = true, LabelText = p.Name, MinPercent = 0 },
                new El(Tag.B, new Markup((ref Html h) => h.Text(Fmt.Percent1(ref h, p.Cpu)))))).ToArray()).Class("ov-top");
        return new Card("perf.top", list, new El(Tag.P, new LinkButton("/prozesse?host=" + host, "perf.all_processes", ButtonKind.Quiet) { IconName = "list" }));
    }

    public override void Define(PageBody page)
    {
        var data = _view.Data;
        page.Title("perf.title").Sub("perf.sub");
        page.Add(new MachineBar(_view.Machines, "/leistung"));
        if (!data.Host.Online) { page.Add(new Card(null, new EmptyState("power", "host.is_off", "host.is_off_text"))); return; }
        page.Add(new PerfTiles(data, _tile, "/leistung"));
        page.Add(Big(data.Tiles.First(t => t.Id == _tile)));
        page.Add(new El(Tag.Div, new Card("perf.cores", new CoreGrid(data.Cores)), Consumers()).Class("rk-two"));
    }
}
