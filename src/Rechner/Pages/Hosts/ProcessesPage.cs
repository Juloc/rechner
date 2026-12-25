using System.Globalization;
using Base.Core;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>
/// The processes of one machine as the agreed explorer: search and filter chips with their counts, the switch between the flat list (by load, the default) and the tree, a dense table with a fixed column of icons for priority, force and end, a click that opens
/// the side panel, a right click that opens the row's menu. Read only in V1: every action leads to the page that says it comes with V1.1. The page works without script (PAGE-01): sorting, filter, search, tree and the panel (<c>?panel=</c>) are addresses.
/// </summary>
[Page("/processes", RechnerPermissions.Read)]
public sealed class ProcessesPage(ReadProcesses read, HostsTicker ticker) : Page
{
    private ProcessList? _list;
    private string _order = "";
    private string _search = "", _filter = "all", _hostId = "";
    private TableSort _sort;
    private bool _tree;
    private Guid? _panelId;

    /// <summary>Set by the part: only the shown machine is asked.</summary>
    internal bool RegionOnly { get; init; }

    /// <summary>The token of the view whose order the part keeps (its query <c>o</c>); a page makes a new one, so a click on a column sorts anew.</summary>
    internal string? PartOrder { get; init; }

    private bool _act;

    public override async ValueTask Load(PageContext c)
    {
        _act = c.Allows(RechnerPermissions.Act);
        if (c.Caller is { } me) ticker.Watch(me.UserId, HostsTicker.Processes);
        _order = PartOrder ?? ProcessOrders.NewToken();
        _search = (c.Query("q") ?? "").Trim();
        if (_search.Length > 100) _search = _search[..100];
        _filter = ProcessRules.FilterKey(c.Query("f"));
        var (key, desc) = TableSort.Parse(c.Query("sort"), c.Query("dir"), ProcessRules.SortKeys, ProcessRules.DefaultSort, true);
        _tree = c.Query("view") == "tree";
        _panelId = c.QueryGuid(TablePanel<ProcessInfo>.Query);
        var result = await c.Run(read, new ProcessQuery(c.Query("host"), _filter, _search, key, desc, _tree, _panelId, _order, RegionOnly));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        _hostId = _list!.Machines.Selected?.Id ?? c.Query("host") ?? "";
        _sort = new TableSort(key, desc, Address(sort: false));
    }

    /// <summary>The address of this page with what the person chose; each part left out is the one a link changes.</summary>
    private string Address(bool filter = true, bool search = true, bool view = true, bool sort = true)
    {
        var parts = new List<string> { "host=" + Uri.EscapeDataString(_hostId) };
        if (filter && _filter != "all") parts.Add("f=" + _filter);
        if (search && _search.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_search));
        if (view && _tree) parts.Add("view=tree");
        if (sort && !_tree && _sort.Base is not null && !_sort.IsDefault(ProcessRules.DefaultSort, true)) parts.Add("sort=" + _sort.Key + "&dir=" + (_sort.Descending ? "desc" : "asc"));
        return "/processes?" + string.Join('&', parts);
    }

    // the filters in one line (base FilterBar, form C): it says itself what is chosen, and keeps the machine, the order and the form of the list
    private FilterBar Bar()
    {
        var keep = new List<(string, string)> { ("host", _hostId) };
        if (!_tree && _sort.Base is not null && !_sort.IsDefault(ProcessRules.DefaultSort, true)) { keep.Add(("sort", _sort.Key)); keep.Add(("dir", _sort.Descending ? "desc" : "asc")); }
        var counts = _list!.Counts;
        static Choice C(string value, int count) => new(value, "proc.f_" + value, Badge: count.ToString(CultureInfo.InvariantCulture));
        return new FilterBar("proc.filter", "/processes",
            [FilterItem.Select("f", "proc.filter", [C("all", counts.All), C("mine", counts.Mine), C("system", counts.System), C("container", counts.Container), C("attention", counts.Attention)], _filter, "all")])
        {
            SearchValue = _search, SearchPlaceholderKey = "proc.search_ph", SearchLabelKey = "proc.search", Keep = keep,
            Views = new ViewSwitch("view", _tree ? "tree" : "list", new ViewChoice("list", "proc.v_list", Ic.List), new ViewChoice("tree", "proc.v_tree", "branch")),
        };
    }

    private static void Origin(ref Html h, ProcessInfo p)
    {
        if (p.Origin.Kind == OriginKind.System) h.T("origin.system");
        else h.T("origin." + p.Origin.Kind.ToString().ToLowerInvariant(), "name", p.Origin.Name);
    }

    private Column<ProcessInfo>[] Columns(HostSummary host)
    {
        // the panel keeps search, filter, order and form of the list: closing it comes back to them
        var here = Address();
        var panel = new Func<ProcessInfo, string>(p => ProcessRef.Of(HostIndex(host), p.Pid).ToString());
        var ramTotalMb = Math.Max(1, host.MemTotalGb * 1024);
        return
        [
            new("proc.col.name", (ref Html h, ProcessInfo p) => h.Text(p.Name)) { SortKey = "name", Width = ColumnWidth.Medium, Link = (ref Html h, ProcessInfo p) => { if (p.State != ProcState.Ended) h.Set(Attr.Href, here + "&panel=" + panel(p)); } },
            new("proc.col.state", static (ref Html h, ProcessInfo p) => Tags.Process(ref h, p.State)) { SortKey = "state", State = true },
            new("proc.col.origin", static (ref Html h, ProcessInfo p) => Origin(ref h, p)) { SortKey = "origin", From = ColumnFrom.M, Width = ColumnWidth.Medium },
            new("proc.col.pid", static (ref Html h, ProcessInfo p) => { if (p.State != ProcState.Ended) h.Number(p.Pid); }) { SortKey = "pid", End = true, From = ColumnFrom.M, PhoneHide = true },
            new("proc.col.user", static (ref Html h, ProcessInfo p) => h.Text(p.User)) { SortKey = "user", From = ColumnFrom.L, PhoneHide = true },
            new("proc.col.cpu", static (ref Html h, ProcessInfo p) => { if (p.State == ProcState.Ended) return; new Meter(Math.Min(p.Cpu, 100), 100) { Bare = true, LabelKey = "proc.col.cpu", MinPercent = 0 }.Write(ref h); h.Text(" " + Fmt.Percent1(ref h, p.Cpu)); }) { SortKey = "cpu", End = true, Width = ColumnWidth.Narrow },
            new("proc.col.ram", (ref Html h, ProcessInfo p) => { if (p.State == ProcState.Ended) return; new Meter(Math.Min(p.RamMb, ramTotalMb), ramTotalMb) { Bare = true, LabelKey = "proc.col.ram", MinPercent = 0 }.Write(ref h); h.Text(" " + Fmt.Mb(ref h, p.RamMb)); }) { SortKey = "ram", End = true, From = ColumnFrom.M, PhoneHide = true, Width = ColumnWidth.Narrow },
            new("proc.col.disk", static (ref Html h, ProcessInfo p) => { if (p.State != ProcState.Ended) h.T("proc.rw", ("r", Fmt.Mb(ref h, p.DiskReadMb)), ("w", Fmt.Mb(ref h, p.DiskWriteMb))); }) { End = true, From = ColumnFrom.Xl, PhoneHide = true },
            new("proc.col.threads", static (ref Html h, ProcessInfo p) => { if (p.State != ProcState.Ended) h.Number(p.Threads); }) { End = true, From = ColumnFrom.Xl, PhoneHide = true },
            new("proc.col.up", static (ref Html h, ProcessInfo p) => { if (p.State != ProcState.Ended) Fmt.Uptime(ref h, p.UptimeMinutes); }) { SortKey = "up", End = true, From = ColumnFrom.Xl, PhoneHide = true },
        ];
    }

    private int HostIndex(HostSummary host) { var i = _list!.Machines.All.ToList().FindIndex(m => m.Id == host.Id); return Math.Max(i, 0); }

    private TableSelection<ProcessInfo> Chosen() => new("/soon/end", "pid", static (ref Html h, ProcessInfo p) => h.Set(Attr.Value, p.Pid.ToString(CultureInfo.InvariantCulture)),
        new BulkAction("act.priority", "priority", "sliders"), new BulkAction("act.force", "force", "x-circle"), new BulkAction("act.end", "end", "power", ButtonKind.Primary))
    { Choosable = static p => p.State != ProcState.Ended };

    internal bool Loaded => _list is not null;

    internal Machines? Shown => _list?.Machines;

    internal HostProblem Trouble => _list!.Machines.Problem;

    /// <summary>What stands in the page's region: the table (search, chips and view in its head, ticks and an open menu are not touched by an update), or why there is none.</summary>
    internal IComponent[] Content()
    {
        if (_list!.Machines.Failed) return LiveNumbers.Under(_list.Machines, "/processes", _act, ProblemView.For(_list.Machines.Problem, _list.Machines.Selected is not null));
        var host = _list!.Machines.Selected!;
        var index = HostIndex(host);
        IReadOnlyList<ProcessInfo> rows = _list!.Rows;
        Func<ProcessInfo, IReadOnlyList<ProcessInfo>?>? children = null;
        if (_tree)
        {
            var map = ProcessRules.Children(rows);
            rows = rows.Where(p => ProcessRules.IsRoot(_list!.Rows, p)).ToList();
            children = p => map.TryGetValue(p.Pid, out var kids) ? kids : null;
        }
        var sel = Chosen();
        // no process at all is not a search that found nothing: there is nothing to change
        IComponent empty = !host.Online ? new EmptyState("power", "host.is_off", "host.is_off_text")
            : _list!.Counts.All == 0 ? new EmptyState(Ic.List, "proc.empty", "proc.empty_text") : new EmptyState(Ic.Search, "proc.none", "proc.none_text");
        var open = _list!.Panel;
        var table = new Table<ProcessInfo>(rows, Columns(host), "proc.none")
        {
            LabelKey = "proc.title", Explorer = true, Key = "procs", Head = Bar(), Empty = empty, Children = children,
            Sort = _tree ? null : _sort,
            Selection = host.Online ? sel : null,
            // an ended row is dimmed and has nothing to do: no tick, no panel, no action, no menu
            Off = static p => p.State == ProcState.Ended,
            Panel = new TablePanel<ProcessInfo>("/processes/", "/panel", p => ProcessRef.Of(index, p.Pid)) { Has = static p => p.State != ProcState.Ended, IsOpen = p => open is not null && p.Pid == open.Pid },
            RowMenu = new TableMenu<ProcessInfo>(p => p.State == ProcState.Ended ? ProcessRef.Ended(index, p.Pid) : ProcessRef.Of(index, p.Pid),
                MenuItem.Link("act.details", Address() + "&panel=" + TableMenu<ProcessInfo>.IdMark, "info").Not("ended"),
                MenuItem.Link("act.priority_menu", "/soon/priority", "sliders").Not("ended"),
                MenuItem.Link("act.copy_command", "/soon/copy", "copy").Not("ended"),
                MenuItem.Separator(),
                MenuItem.Link("act.end", "/soon/end", "power").Not("ended"),
                MenuItem.Link("act.force_now", "/soon/force", "x-circle", danger: true).Not("ended")) { Button = false, Flags = static p => p.State == ProcState.Ended ? "ended" : "" },
            Actions = static (ref Html h, ProcessInfo p) =>
            {
                if (p.State is ProcState.Zombie or ProcState.Ended) { RowAction.Gap(ref h); RowAction.Gap(ref h); RowAction.Gap(ref h); return; }
                RowAction.Link(ref h, "/soon/", "priority", "", "act.priority", "sliders");
                RowAction.Link(ref h, "/soon/", "force", "", "act.force", "x-circle", RowKind.Danger);
                RowAction.Link(ref h, "/soon/", "end", "", "act.end", "power");
            },
            Foot = new Say("proc.shown", ("n", _list!.Rows.Count(p => p.State != ProcState.Ended).ToString(CultureInfo.InvariantCulture)), ("all", _list!.Counts.All.ToString(CultureInfo.InvariantCulture))),
        };
        return LiveNumbers.Under(_list.Machines, "/processes", _act, table);
    }

    public override void Define(PageBody page)
    {
        page.Title("proc.title").Sub("proc.sub");
        var live = Address().Replace("/processes?", "/processes/live?") + (_panelId is { } id ? "&" + TablePanel<ProcessInfo>.Query + "=" + id : "") + "&o=" + _order;
        page.Add(LiveNumbers.Region(HostsTicker.Processes, live, Content()));
        if (_list!.Machines.Failed) return;
        var host = _list.Machines.Selected!;
        var sel = Chosen();
        if (host.Online) page.Add(new ActionBar(null, null) { Pill = true, SelectionForm = sel.FormId, SelectionActions = sel.PillActions() });
        if (_list.Panel is { } open) page.Add(ProcessPanel.Build(host, open, _list.PanelParent, Address()));
    }
}

/// <summary>The numbers of the page again, for its region (<see cref="LiveNumbers"/>): the same query, the same checks, the same markup.</summary>
[Part("/processes/live", RechnerPermissions.Read)]
public sealed class ProcessesLivePart(ReadProcesses read, HostsTicker ticker) : Part
{
    private IComponent[] _content = [];

    public override async ValueTask Load(PageContext c)
    {
        var page = new ProcessesPage(read, ticker) { PartOrder = c.Query("o") ?? "", RegionOnly = true };
        await page.Load(c);
        if (!page.Loaded || LiveNumbers.Keep(c, ticker, HostsTicker.Processes, page.Shown, page.Trouble)) { c.Fail(Base.Core.Error.NotFound()); return; }
        _content = page.Content();
    }

    public override IComponent Define() => new LivePiece(_content);
}
