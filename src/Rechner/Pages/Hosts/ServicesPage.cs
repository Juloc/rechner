using System.Globalization;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>The services of one machine (decision 9 of the owner): name, state, whether it starts with the machine, how long it has run, memory and its description; icons for start/stop and restart (they lead to the page that asks first, ActionPage) and for logs (V1.1), chips for running, failed and off.</summary>
[Page("/dienste", RechnerPermissions.Read)]
public sealed class ServicesPage(ReadServices read) : Page
{
    private ServiceList _list = null!;
    private string _search = "", _filter = "all";

    public override async ValueTask Load(PageContext c)
    {
        _search = (c.Query("q") ?? "").Trim();
        if (_search.Length > 100) _search = _search[..100];
        _filter = ServiceRules.FilterKey(c.Query("f"));
        var result = await c.Run(read, new ServiceQuery(c.Query("host"), _filter, _search));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    private string With(string filter) => "/dienste?host=" + _list.Machines.Selected!.Id + (filter == "all" ? "" : "&f=" + filter) + (_search.Length > 0 ? "&q=" + Uri.EscapeDataString(_search) : "");

    private IComponent Bar()
    {
        var keep = new List<(string, string)> { ("host", _list.Machines.Selected!.Id) };
        if (_filter != "all") keep.Add(("f", _filter));
        var c = _list.Counts;
        return new El(Tag.Div,
            new Toolbar("svc.search", "/dienste") { SearchValue = _search, SearchPlaceholderKey = "svc.search_ph", Keep = keep },
            new FilterChips("svc.filter",
                new CountChip(With("all"), "svc.f_all", c.All, _filter == "all"), new CountChip(With("running"), "svc.f_running", c.Running, _filter == "running"),
                new CountChip(With("failed"), "svc.f_failed", c.Failed, _filter == "failed"), new CountChip(With("off"), "svc.f_off", c.Off, _filter == "off"))).Class("table-bar-head");
    }

    private static readonly Column<MachineService>[] Columns =
    [
        new("svc.col.name", static (ref Html h, MachineService s) => { h.Text(s.Name); h.Open(Tag.Span); h.Class("rm"u8); h.Text(".service"); h.Close(Tag.Span); }) { Width = ColumnWidth.Medium },
        new("svc.col.state", static (ref Html h, MachineService s) => Tags.Service(ref h, s.State)) { State = true },
        new("svc.col.boot", static (ref Html h, MachineService s) => { if (s.OnBoot is null) h.Text("–"); else if (s.OnBoot == true) h.T("svc.boot_on"); else { h.Open(Tag.Span); h.Class("rm"u8); h.T("svc.boot_off"); h.Close(Tag.Span); } }) { From = ColumnFrom.M, PhoneHide = true },
        new("svc.col.up", static (ref Html h, MachineService s) => Fmt.Uptime(ref h, s.UptimeMinutes)) { End = true, From = ColumnFrom.M, PhoneHide = true },
        new("svc.col.ram", static (ref Html h, MachineService s) => h.Text(s.RamMb is { } r ? Fmt.Mb(ref h, r) : "–")) { End = true, From = ColumnFrom.L, PhoneHide = true },
        new("svc.col.desc", static (ref Html h, MachineService s) => { h.Open(Tag.Span); h.Class("cut"u8); if (s.DescriptionKey is { } k) h.T(k); else h.Text(s.Description ?? ""); h.Close(Tag.Span); }) { From = ColumnFrom.L, OwnLine = true },
    ];

    /// <summary>A service's name has dots, at signs and colons, which a row's address key may not have: the button is the base's <see cref="PostButton"/> that leads to the page that asks first (<see cref="ActionPage"/>), the name in the query.</summary>
    private static void Act(ref Html h, string what, string hostId, string name, string labelKey, string icon) =>
        new PostButton("", labelKey) { ConfirmHref = "/aktion/" + what + "?from=%2Fdienste&host=" + Uri.EscapeDataString(hostId) + "&unit=" + Uri.EscapeDataString(name + ".service"), Kind = ButtonKind.Quiet, IconName = icon, IconOnly = true }.Write(ref h);

    public override void Define(PageBody page)
    {
        page.Title("svc.title").Sub("svc.sub");
        if (_list.Machines.All.Count > 0) page.Add(new MachineBar(_list.Machines, "/dienste"));
        if (_list.Machines.Failed) { page.Add(ProblemView.For(_list.Machines.Problem, _list.Machines.Selected is not null)); return; }
        var host = _list.Machines.Selected!;
        IComponent empty = host.Online ? new EmptyState(Ic.Search, "svc.none", "svc.none_text") : new EmptyState("power", "host.is_off", "host.is_off_text");
        page.Add(new Table<MachineService>(_list.Rows, Columns, "svc.none")
        {
            LabelKey = "svc.title", Explorer = true, Head = Bar(), Empty = empty,
            Actions = (ref Html h, MachineService s) =>
            {
                var running = s.State is ServiceState.Run or ServiceState.Start;
                Act(ref h, running ? "stop" : "start", host.Id, s.Name, running ? "act.stop" : "act.start", running ? "pause" : "play");
                Act(ref h, "restart", host.Id, s.Name, "act.restart", "refresh");
                RowAction.Link(ref h, "/soon/", "logs", "", "act.logs", "file");
            },
            Foot = new Say("svc.shown", ("n", _list.Rows.Count.ToString(CultureInfo.InvariantCulture)), ("all", _list.Counts.All.ToString(CultureInfo.InvariantCulture))),
        });
    }
}
