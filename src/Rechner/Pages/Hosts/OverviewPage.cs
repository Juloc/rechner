using System.Globalization;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>
/// The first page (decision 3 of the owner, 10 December): the picture of the situation like the Docker app's. Numbers on top (each a link to what it counts), then "Must be done" and "Risky" side by side, then one row per machine with its last minute as small lines and
/// the icons that lead on. One service reads all of it (one call, no trip of its own: the machines are in memory).
/// </summary>
[Page("/", RechnerPermissions.Read)]
public sealed class OverviewPage(ReadOverview read, ReadActions readActions) : Page
{
    private OverviewData _data = null!;
    private IReadOnlyList<ActionRow> _history = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        var history = await c.Run(readActions, default);
        if (history.Ok) _history = history.Value;       // the history is a foot: a page that cannot read it still shows the machines
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private IComponent Tiles()
    {
        var hosts = _data.Hosts;
        var look = _data.Must.Where(i => i.Danger).ToList();
        var open = hosts.Sum(x => x.UpdatesOpen);
        var security = hosts.Sum(x => x.UpdatesSecurity);
        var reboot = hosts.Where(x => x.NeedsReboot).ToList();
        var on = hosts.Count(x => x.Online);
        return new StatTiles("overview.tiles",
            new("tile.online", new Text(N(on)), new Say("tile.online_sub", ("n", N(hosts.Count))), "", "/leistung"),
            new("tile.look", new Text(N(look.Count)), new Say("tile.look_sub", ("hosts", string.Join(", ", look.Select(i => i.Host).Distinct()))), look.Count > 0 ? "d" : ""),
            new("tile.updates", new Text(N(open)), new Say("tile.updates_sub", ("n", N(security))), open > 0 ? "w" : "", "/updates"),
            new("tile.reboot", new Text(N(reboot.Count)), reboot.Count > 0 ? new Say("tile.reboot_sub", ("host", reboot[0].Name)) : new T("tile.reboot_none"), reboot.Count > 0 ? "w" : "", "/updates"),
            new("tile.copy", _data.LastCopyHour < 0 ? new Text("–") : new Say("tile.copy_value", ("hour", _data.LastCopyHour.ToString("00", CultureInfo.InvariantCulture))), new T(_data.LastCopyHour < 0 ? "tile.copy_unknown" : "tile.copy_sub"), "", "/updates"));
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
        new("host.col.name", static (ref Html h, HostSummary x) => h.Text(x.Name)) { Link = static (ref Html h, HostSummary x) => h.Set(Attr.Href, "/leistung?host=" + x.Id), Width = ColumnWidth.Narrow },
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

    private static string IconOf(ActionKind kind) => kind switch { ActionKind.Reboot or ActionKind.Restart => "refresh", ActionKind.Poweroff => "power", ActionKind.Start => "play", _ => "pause" };

    /// <summary>"Verlauf": what the person ran on their machines through the agent, the newest first (the last <see cref="ReadActions.Shown"/>). Nothing is shown before the first action.</summary>
    private IComponent History()
    {
        var rows = _history.Select(a => (IComponent)ListRow.Of(IconOf(a.Kind), a.Ok ? "c" : "d",
            ActionKinds.IsService(a.Kind) ? new Say("act.row." + ActionKinds.Word(a.Kind), ("host", a.HostName), ("unit", a.Target)) : new Say("act.row." + ActionKinds.Word(a.Kind), ("host", a.HostName)),
            new SayAt("act.when", "when", a.Started), null, false, null, [new Badge("act.res." + a.Result, a.Ok ? "ok" : "danger")]));
        return new Card("act.history", new RowList(rows) { Variant = ListVariant.Rows });
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title").Sub("overview.sub");
        if (_data.Problem != HostProblem.None) { page.Add(ProblemView.For(_data.Problem, false)); return; }
        page.Add(new MachineBar(new Machines(_data.Hosts, null), "/"));
        page.Add(new El(Tag.H2, new T("overview.how")).Class("sec"));
        page.Add(Tiles());
        page.Add(new El(Tag.Div, Items("overview.must", _data.Must), Items("overview.risky", _data.Risky)).Class("ov-two"));
        page.Add(new El(Tag.H2, new T("overview.machines")).Class("sec"));
        page.Add(new Table<HostSummary>(_data.Hosts, Columns(), "overview.none")
        {
            LabelKey = "overview.machines", Explorer = true,
            Actions = static (ref Html h, HostSummary x) =>
            {
                if (!x.Online) { RowAction.Gap(ref h); RowAction.Gap(ref h); RowAction.Gap(ref h); RowAction.Gap(ref h); return; }
                RowAction.Link(ref h, "/leistung?host=", x.Id, "", "nav.performance", "activity");
                RowAction.Link(ref h, "/prozesse?host=", x.Id, "", "nav.processes", "list");
                RowAction.Link(ref h, "/aktion/reboot?from=%2F&host=", x.Id, "", "mb.restart", "refresh");
                RowAction.Link(ref h, "/aktion/poweroff?from=%2F&host=", x.Id, "", "mb.shutdown", "power");
            },
        });
        if (_history.Count > 0) page.Add(History());
    }
}
