using System.Globalization;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>The services of one machine (decision 9 of the owner): name, state, whether it starts with the machine, how long it has run, memory and its description; fixed icons for start/stop, restart and logs (they come with V1.1), chips for running, failed and off.</summary>
[Page("/services", RechnerPermissions.Read)]
public sealed class ServicesPage(ReadServices read, HostsTicker ticker) : Page
{
    private ServiceList? _list;
    private string _search = "", _filter = "all", _hostId = "";

    /// <summary>Set by the part: only the shown machine is asked.</summary>
    internal bool RegionOnly { get; init; }

    public override async ValueTask Load(PageContext c)
    {
        if (c.Caller is { } me) ticker.Watch(me.UserId, HostsTicker.Services);
        _search = (c.Query("q") ?? "").Trim();
        if (_search.Length > 100) _search = _search[..100];
        _filter = ServiceRules.FilterKey(c.Query("f"));
        var result = await c.Run(read, new ServiceQuery(c.Query("host"), _filter, _search, RegionOnly));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        _hostId = _list.Machines.Selected?.Id ?? c.Query("host") ?? "";
    }

    private string With(string filter) => "/services?host=" + Uri.EscapeDataString(_hostId) + (filter == "all" ? "" : "&f=" + filter) + (_search.Length > 0 ? "&q=" + Uri.EscapeDataString(_search) : "");

    private IComponent Bar()
    {
        var keep = new List<(string, string)> { ("host", _list!.Machines.Selected!.Id) };
        if (_filter != "all") keep.Add(("f", _filter));
        var c = _list!.Counts;
        return new El(Tag.Div,
            new Toolbar("svc.search", "/services") { SearchValue = _search, SearchPlaceholderKey = "svc.search_ph", Keep = keep },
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

    internal bool Loaded => _list is not null;

    internal Machines? Shown => _list?.Machines;

    internal HostProblem Trouble => _list!.Machines.Problem;

    /// <summary>What stands in the page's region: the list (search and chips in its head are not touched by an update), or why there is none.</summary>
    internal IComponent[] Content()
    {
        if (_list!.Machines.Failed) return [ProblemView.For(_list.Machines.Problem, _list.Machines.Selected is not null)];
        var host = _list.Machines.Selected!;
        IComponent empty = host.Online ? new EmptyState(Ic.Search, "svc.none", "svc.none_text") : new EmptyState("power", "host.is_off", "host.is_off_text");
        var table = new Table<MachineService>(_list!.Rows, Columns, "svc.none")
        {
            LabelKey = "svc.title", Explorer = true, Head = Bar(), Empty = empty,
            Actions = static (ref Html h, MachineService s) =>
            {
                var running = s.State is ServiceState.Run or ServiceState.Start;
                // the name in the address also tells the rows apart, so the live region changes the right one
                var of = "?s=" + Uri.EscapeDataString(s.Name);
                RowAction.Link(ref h, "/soon/", running ? "stop" : "start", of, running ? "act.stop" : "act.start", running ? "pause" : "play");
                RowAction.Link(ref h, "/soon/", "restart-service", of, "act.restart", "refresh");
                RowAction.Link(ref h, "/soon/", "logs", of, "act.logs", "file");
            },
            Foot = new Say("svc.shown", ("n", _list!.Rows.Count.ToString(CultureInfo.InvariantCulture)), ("all", _list!.Counts.All.ToString(CultureInfo.InvariantCulture))),
        };
        return [table];
    }

    public override void Define(PageBody page)
    {
        page.Title("svc.title").Sub("svc.sub");
        if (_list!.Machines.All.Count > 0) page.Add(new MachineBar(_list.Machines, "/services"));
        page.Add(LiveNumbers.Region(HostsTicker.Services, With(_filter).Replace("/services?", "/services/live?"), Content()));
    }
}

/// <summary>The numbers of the page again, for its region (<see cref="LiveNumbers"/>): the same query, the same checks, the same markup.</summary>
[Part("/services/live", RechnerPermissions.Read)]
public sealed class ServicesLivePart(ReadServices read, HostsTicker ticker) : Part
{
    private IComponent[] _content = [];

    public override async ValueTask Load(PageContext c)
    {
        var page = new ServicesPage(read, ticker) { RegionOnly = true };
        await page.Load(c);
        if (!page.Loaded || LiveNumbers.Keep(c, ticker, HostsTicker.Services, page.Shown, page.Trouble)) { c.Fail(Base.Core.Error.NotFound()); return; }
        _content = page.Content();
    }

    public override IComponent Define() => new LivePiece(_content);
}
