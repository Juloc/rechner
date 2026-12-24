using System.Globalization;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>
/// The first page (decision 3 of the owner, 10 December): the picture of the situation like the Docker app's. Numbers on top (each a link to what it counts), then "Must be done" and "Risky" side by side, then one row per machine with its last minute as small lines and
/// the icons that lead on. One service reads all of it (one call, no trip of its own: the machines are in memory).
/// </summary>
[Page("/", RechnerPermissions.Read)]
public sealed class OverviewPage(ReadOverview read, HostsTicker ticker) : Page
{
    private OverviewData? _data;

    public override async ValueTask Load(PageContext c)
    {
        if (c.Caller is { } me) ticker.Watch(me.UserId, HostsTicker.Overview);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private IComponent Tiles()
    {
        var hosts = _data!.Hosts;
        var look = _data!.Must.Where(i => i.Danger).ToList();
        var open = hosts.Sum(x => x.UpdatesOpen);
        var security = hosts.Sum(x => x.UpdatesSecurity);
        var reboot = hosts.Where(x => x.NeedsReboot).ToList();
        var on = hosts.Count(x => x.Online);
        return new StatTiles("overview.tiles",
            new("tile.online", new Text(N(on)), new Say("tile.online_sub", ("n", N(hosts.Count))), "", "/performance"),
            new("tile.look", new Text(N(look.Count)), new Say("tile.look_sub", ("hosts", string.Join(", ", look.Select(i => i.Host).Distinct()))), look.Count > 0 ? "d" : ""),
            new("tile.updates", new Text(N(open)), new Say("tile.updates_sub", ("n", N(security))), open > 0 ? "w" : "", "/updates"),
            new("tile.reboot", new Text(N(reboot.Count)), reboot.Count > 0 ? new Say("tile.reboot_sub", ("host", reboot[0].Name)) : new T("tile.reboot_none"), reboot.Count > 0 ? "w" : "", "/updates"),
            new("tile.copy", _data!.LastCopyHour < 0 ? new Text("–") : new Say("tile.copy_value", ("hour", _data!.LastCopyHour.ToString("00", CultureInfo.InvariantCulture))), new T(_data!.LastCopyHour < 0 ? "tile.copy_unknown" : "tile.copy_sub"), "", "/updates"));
    }

    private static IComponent Items(string titleKey, IReadOnlyList<AttentionItem> items)
    {
        var rows = items.Select(i =>
        {
            var values = new[] { ("host", i.Host), ("subject", i.Subject), ("n", N(i.N)), ("m", N(i.M)) };
            return (IComponent)ListRow.Of(i.Icon, i.Danger ? "danger" : "warn", new Say("attn." + i.Kind + ".t", values), new Say("attn." + i.Kind + ".d", values), null, false, null, [new LinkButton(i.Href, i.ActionKey, ButtonKind.Quiet)]);
        });
        return new Card(titleKey, new RowList(rows) { Variant = ListVariant.Rows });
    }

    private Column<HostSummary>[] Columns() =>
    [
        new("host.col.name", static (ref Html h, HostSummary x) => h.Text(x.Name)) { Link = static (ref Html h, HostSummary x) => h.Set(Attr.Href, "/performance?host=" + x.Id), Width = ColumnWidth.Narrow },
        new("host.col.state", static (ref Html h, HostSummary x) => { if (x.Problem == HostProblem.NoAgent) Badge.Write(ref h, "problem.noagent_short", "no", "plug", true); else Tags.Host(ref h, x.State); }) { State = true },
        new("host.col.system", static (ref Html h, HostSummary x) => h.Text(x.Os)) { From = ColumnFrom.Xl, PhoneHide = true },
        new("host.col.cpu_spark", static (ref Html h, HostSummary x) => { if (x.Online) new Spark(x.CpuSeries) { LabelKey = "perf.last_minute", Min = 0, Tone = x.Cpu >= 90 ? "warn" : "" }.Write(ref h); else h.Text("–"); }) { From = ColumnFrom.L, PhoneHide = true, Width = ColumnWidth.Narrow },
        new("host.col.now", static (ref Html h, HostSummary x) => h.Text(x.Online ? Fmt.Percent(ref h, x.Cpu) : "–")) { End = true },
        new("host.col.ram_spark", static (ref Html h, HostSummary x) => { if (x.Online) new Spark(x.MemSeries) { LabelKey = "perf.last_minute", Min = 0 }.Write(ref h); else h.Text("–"); }) { From = ColumnFrom.L, PhoneHide = true, Width = ColumnWidth.Narrow },
        new("host.col.ram_now", static (ref Html h, HostSummary x) => { if (x.Online) h.T("host.ram_of", ("used", Fmt.Gb(ref h, x.MemUsedGb)), ("total", Fmt.Number(ref h, x.MemTotalGb, 0))); else h.Text("–"); }) { End = true, From = ColumnFrom.M },
        new("host.col.disk", static (ref Html h, HostSummary x) => { if (!x.Online) { h.Text("–"); return; } new Meter(x.DiskPercent, 100) { Bare = true, LabelKey = "host.col.disk", Tone = x.DiskPercent >= 90 ? "danger" : "" }.Write(ref h); h.Text(" " + Fmt.Percent(ref h, x.DiskPercent)); }) { End = true, From = ColumnFrom.L, PhoneHide = true },
        new("host.col.updates", static (ref Html h, HostSummary x) => { if (!x.Online) h.Text("?"); else if (x.UpdatesOpen == 0) h.Text("0"); else h.T("host.updates_of", ("n", x.UpdatesOpen.ToString(CultureInfo.InvariantCulture)), ("s", x.UpdatesSecurity.ToString(CultureInfo.InvariantCulture))); }) { End = true, From = ColumnFrom.M },
        new("host.col.reboot", static (ref Html h, HostSummary x) => { if (x.NeedsReboot) h.T("common.yes"); else h.Text("–"); }) { From = ColumnFrom.Xl, PhoneHide = true },
        new("host.col.up", static (ref Html h, HostSummary x) => { if (x.Online) h.T("uptime.d", "n", x.UptimeDays.ToString(CultureInfo.InvariantCulture)); else h.T("host.off_short"); }) { End = true, From = ColumnFrom.Xl, PhoneHide = true },
    ];

    internal bool Loaded => _data is not null;

    internal HostProblem Trouble => _data!.Problem != HostProblem.None ? _data.Problem : _data.Hosts.Select(h => h.Problem).FirstOrDefault(LiveNumbers.Momentary);

    /// <summary>What stands in the page's region: the numbers, or why there are none.</summary>
    internal IComponent[] Content()
    {
        if (_data!.Problem != HostProblem.None) return [ProblemView.For(_data.Problem, false)];
        var site = _data.Site;
        var machines = new Table<HostSummary>(_data!.Hosts, Columns(), "overview.none")
        {
            LabelKey = "overview.machines", Explorer = true,
            Actions = (ref Html h, HostSummary x) =>
            {
                if (!x.Online) { RowAction.Gap(ref h); RowAction.Gap(ref h); RowAction.Gap(ref h); RowAction.Gap(ref h); Manage(ref h, site, x); return; }
                RowAction.Link(ref h, "/performance?host=", x.Id, "", "nav.performance", "activity");
                RowAction.Link(ref h, "/processes?host=", x.Id, "", "nav.processes", "list");
                RowAction.Link(ref h, "/soon/", "restart", "", "mb.restart", "refresh");
                RowAction.Link(ref h, "/soon/", "shutdown", "", "mb.shutdown", "power");
                Manage(ref h, site, x);
            },
        };
        return LiveNumbers.Under(new Machines(_data.Hosts, null), "/",
        [
            new El(Tag.H2, new T("overview.how")).Class("sec"),
            Tiles(),
            new El(Tag.Div, Items("overview.must", _data.Must), Items("overview.risky", _data.Risky)).Class("ov-two"),
            new El(Tag.H2, new T("overview.machines")).Class("sec"),
            machines,
        ]);
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title").Sub("overview.sub");
        // the list of the machines is JulOS's: there a machine is added, and named, paired or removed (the last icon of its row)
        if (_data!.Site is { } site && _data.Problem is (HostProblem.None or HostProblem.NoHosts))
            page.Add(new ActionBar(null, null, [new LinkButton(site + "/hosts/new", "host.add", ButtonKind.Primary) { IconName = "plus", NewTab = true }]) { Pill = true });
        page.Add(LiveNumbers.Region(HostsTicker.Overview, "/overview/live", Content()));
    }

    private static void Manage(ref Html h, string? site, HostSummary x)
    {
        if (site is not null) RowAction.Link(ref h, site + "/hosts/", x.Id, "", "host.manage", "sliders", newTab: true);
    }
}

/// <summary>The numbers of the page again, for its region (<see cref="LiveNumbers"/>): the same query, the same checks, the same markup.</summary>
[Part("/overview/live", RechnerPermissions.Read)]
public sealed class OverviewLivePart(ReadOverview read, HostsTicker ticker) : Part
{
    private IComponent[] _content = [];

    public override async ValueTask Load(PageContext c)
    {
        var page = new OverviewPage(read, ticker);
        await page.Load(c);
        if (!page.Loaded || LiveNumbers.Keep(c, ticker, HostsTicker.Overview, null, page.Trouble)) { c.Fail(Base.Core.Error.NotFound()); return; }
        _content = page.Content();
    }

    public override IComponent Define() => new LivePiece(_content);
}
