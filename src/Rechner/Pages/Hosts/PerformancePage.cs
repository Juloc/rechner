using System.Globalization;
using Base.Service;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>
/// The performance of one machine (decisions 1 and 2 of the owner, 10 December): tiles for everything at a glance, a click on a tile shows it big (the curve with its facts), under it the cores and the biggest consumers. The curve has the ranges Live, 1 hour,
/// 24 hours and 7 days: Live is the last minute from the machine, the others are drawn on the server from the table <c>samples</c> (the sampler keeps it), so the page works without script (PAGE-01).
/// A range that has too few rows yet says so in one sentence (UI-RULES D6).
/// </summary>
[Page("/performance", RechnerPermissions.Read)]
public sealed class PerformancePage(ReadPerformance read, HostsTicker ticker) : Page
{
    private static readonly string[] Ranges = ["live", "1h", "24h", "7d"];
    private const int MinPoints = 2;

    private PerformanceView? _view;
    private string _tile = "cpu", _range = "live", _language = "en", _hostId = "", _askedTile = "cpu";
    private TimeZoneInfo _zone = TimeZoneInfo.Utc;

    /// <summary>Set by the part: only what its region holds is read (the shown machine, no history for a range).</summary>
    internal bool RegionOnly { get; init; }

    private bool _act;

    public override async ValueTask Load(PageContext c)
    {
        _act = c.Allows(RechnerPermissions.Act);
        if (c.Caller is { } me) ticker.Watch(me.UserId, HostsTicker.Performance);
        var range = c.Query("range");
        _range = Array.IndexOf(Ranges, range) >= 0 ? range! : "live";
        var result = await c.Run(read, new PerformanceQuery(c.Query("host"), RegionOnly ? "live" : _range, RegionOnly));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var tile = c.Query("tile");
        _hostId = _view!.Machines.Selected?.Id ?? c.Query("host") ?? "";
        _askedTile = tile is { Length: > 0 and <= 20 } ? tile : "cpu";
        if (_view.Data is null) return;
        _tile = _view!.Data.Tiles.Any(t => t.Id == tile) ? tile! : "cpu";
        _language = c.Caller?.Language ?? "en";
        _zone = c.Request.HttpContext.RequestServices.GetService(typeof(Zones)) is Zones zones ? zones.For(c.Caller) : TimeZoneInfo.Utc;
    }

    private string Address(string tile, string range) => "/performance?host=" + _view!.Data!.Host.Id + "&tile=" + tile + (range == "live" ? "" : "&range=" + range);

    private IComponent Big(PerfTile tile)
    {
        var n = tile.Series.Count;
        IComponent body;
        Chart? curve = null;
        if (_range != "live" && !TryHistory(tile, out curve))
            body = new El(Tag.P, new T("perf.history_short")).Class("muted").Class("rk-later");
        else
        {
            var chart = _range == "live"
                ? new Chart("perf-big", [ChartSeries.Keyed("perf." + tile.Metric.ToString().ToLowerInvariant(), 0, "neutral")], tile.Series.Select((v, i) => new ChartPoint("-" + (n - 1 - i) + " s", [v])).ToArray()) { Height = 220, Format = null }
                : curve!;
            var note = _range != "live" && tile.Metric == Metric.Disk ? new El(Tag.P, new T("perf.disk_total")).Class("muted") : null;
            IComponent left = note is null ? chart : new El(Tag.Div, chart, note);
            body = new El(Tag.Div, left, new FactGrid(_view!.Data!.Facts.GetValueOrDefault(tile.Id, []))).Class("rk-big");
        }
        var cap = new Capsule("perf.range",
            new NavLink(Address(tile.Id, "live"), "perf.r_live", _range == "live"), new NavLink(Address(tile.Id, "1h"), "perf.r_1h", _range == "1h"),
            new NavLink(Address(tile.Id, "24h"), "perf.r_24h", _range == "24h"), new NavLink(Address(tile.Id, "7d"), "perf.r_7d", _range == "7d"));
        return new Card(null, new El(Tag.Div, new El(Tag.H2, new Markup((ref Html h) => { MetricWords.Title(ref h, tile); h.Text(" · "); h.T("perf.big_" + tile.Metric.ToString().ToLowerInvariant()); })).Class("ct"), cap).Class("rk-head"), body);
    }

    /// <summary>The chart of the range from the table: its series (a name that is a text key) and what each place holds. False when fewer than two places exist yet.</summary>
    private bool TryHistory(PerfTile tile, out Chart? chart)
    {
        chart = null;
        (ChartSeries[] Series, Func<Sample, double[]?> Pick) columns = tile.Metric switch
        {
            Metric.Memory => ([ChartSeries.Keyed("perf.memory", 0, "neutral")], s => [s.Mem]),
            Metric.Disk => ([ChartSeries.Keyed("perf.series_read", 0), ChartSeries.Keyed("perf.series_write", 1)], s => [s.DiskRead, s.DiskWrite]),
            Metric.Network => ([ChartSeries.Keyed("perf.series_in", 0), ChartSeries.Keyed("perf.series_out", 1)], s => [s.NetIn, s.NetOut]),
            Metric.Temperature => ([ChartSeries.Keyed("perf.temperature", 0, "neutral")], s => s.Temp is { } t ? [t] : null),
            _ => ([ChartSeries.Keyed("perf.cpu", 0, "neutral")], s => [s.Cpu]),
        };
        var range = SampleMath.ParseRange(_range) ?? HistoryRange.Live;
        var points = new List<ChartPoint>();
        foreach (var row in _view!.History ?? [])
            if (columns.Pick(row) is { } values)
                points.Add(new(SampleMath.Label(row.Minute, _zone, range, _language, false), values, SampleMath.Label(row.Minute, _zone, range, _language, true)));
        if (points.Count < MinPoints) return false;
        chart = new Chart("perf-big", columns.Series, points) { Height = 220, Format = null };
        return true;
    }

    private IComponent Consumers()
    {
        var top = _view!.Data!.Top;
        var host = _view!.Data!.Host.Id;
        IComponent list = top.Count == 0 ? new El(Tag.P, new T("perf.no_consumers")).Class("muted")
            : new El(Tag.Ul, top.Select(p => (IComponent)new El(Tag.Li,
                new El(Tag.A, new Text(p.Name)).Set(Attr.Href, "/processes?host=" + host + "&f=all&q=" + Uri.EscapeDataString(p.Name)),
                new Meter(Math.Min(p.Cpu, 100), 100) { Bare = true, LabelText = p.Name, MinPercent = 0 },
                new El(Tag.B, new Markup((ref Html h) => h.Text(Fmt.Percent1(ref h, p.Cpu)))))).ToArray()).Class("ov-top");
        return new Card("perf.top", list, new El(Tag.P, new LinkButton("/processes?host=" + host, "perf.all_processes", ButtonKind.Quiet) { IconName = "list" }));
    }

    internal bool Loaded => _view is not null;

    internal Machines? Shown => _view?.Machines;

    internal HostProblem Trouble => _view!.Machines.Failed ? _view.Machines.Problem : _view.Data is null ? HostProblem.Unreadable : HostProblem.None;

    private PerformanceData? Numbers => _view!.Machines.Failed || _view.Data is not { Host.Online: true } data ? null : data;

    /// <summary>
    /// What stands in the page's region: the tiles, and for the live curve also the big view, the cores and the consumers (a range of an hour or more is history: it stands outside); or why there are none.
    /// </summary>
    internal IComponent[] Content()
    {
        // the bar says what the region says: not "Live" over a machine that cannot be read
        var machines = _view!.Machines with { Problem = Trouble };
        if (Numbers is not { } data)
            return LiveNumbers.Under(machines, "/performance", _act, Trouble != HostProblem.None ? ProblemView.For(Trouble, machines.Selected is not null) : new Card(null, new EmptyState("power", "host.is_off", "host.is_off_text")));
        var tiles = new PerfTiles(data, _tile, "/performance");
        return LiveNumbers.Under(machines, "/performance", _act, _range == "live" ? [tiles, Big(data.Tiles.First(t => t.Id == _tile)), Lower()] : [tiles]);
    }

    private IComponent Lower() => new El(Tag.Div, new Card("perf.cores", _view!.Data!.Cores.Count > 0 ? new CoreGrid(_view.Data.Cores) : new EmptyState("download", "problem.tooold", "problem.tooold_cores")), Consumers()).Class("rk-two");

    public override void Define(PageBody page)
    {
        page.Title("perf.title").Sub("perf.sub");
        var tile = Numbers is null ? _askedTile : _tile;
        var live = "/performance/live?host=" + Uri.EscapeDataString(_hostId) + "&tile=" + Uri.EscapeDataString(tile) + (_range == "live" ? "" : "&range=" + _range);
        page.Add(LiveNumbers.Region(HostsTicker.Performance, live, Content()));
        if (_range == "live" || Numbers is not { } data) return;
        page.Add(Big(data.Tiles.First(t => t.Id == _tile)));
        page.Add(Lower());
    }
}

/// <summary>The numbers of the page again, for its region (<see cref="LiveNumbers"/>): the same query, the same checks, the same markup.</summary>
[Part("/performance/live", RechnerPermissions.Read)]
public sealed class PerformanceLivePart(ReadPerformance read, HostsTicker ticker) : Part
{
    private IComponent[] _content = [];

    public override async ValueTask Load(PageContext c)
    {
        var page = new PerformancePage(read, ticker) { RegionOnly = true };
        await page.Load(c);
        if (!page.Loaded || LiveNumbers.Keep(c, ticker, HostsTicker.Performance, page.Shown, page.Trouble)) { c.Fail(Base.Core.Error.NotFound()); return; }
        _content = page.Content();
    }

    public override IComponent Define() => new LivePiece(_content);
}
