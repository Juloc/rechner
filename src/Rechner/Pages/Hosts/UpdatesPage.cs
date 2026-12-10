using System.Globalization;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>One package row of the updates table: the machine it belongs to, how a copy is made there, and the package.</summary>
public sealed record UpdateRow(string HostId, string HostName, CopyKind Copy, PackageUpdate Package);

/// <summary>
/// The updates of all machines in ONE table (decision 4 of the owner): a machine is a folding group head, its packages under it with the kind (security, kernel, normal), the size, the source and how a copy is made before installing; rows can be chosen and the
/// pill at the bottom says "Install (copy first)". Read only in V1: the pill and the icons lead to the page that says it comes with V1.1.
/// </summary>
[Page("/updates", RechnerPermissions.Read)]
public sealed class UpdatesPage(ReadUpdates read) : Page
{
    private UpdateList _list = null!;
    private string _search = "", _filter = "all";

    public override async ValueTask Load(PageContext c)
    {
        _search = (c.Query("q") ?? "").Trim();
        if (_search.Length > 100) _search = _search[..100];
        _filter = UpdateRules.FilterKey(c.Query("f"));
        var result = await c.Run(read, new UpdateQuery(_filter, _search));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    private string With(string filter) => "/updates" + (filter == "all" ? "" : "?f=" + filter) + (_search.Length > 0 ? (filter == "all" ? "?" : "&") + "q=" + Uri.EscapeDataString(_search) : "");

    private IComponent Bar()
    {
        var c = _list.Counts;
        return new El(Tag.Div,
            new Toolbar("upd.search", "/updates") { SearchValue = _search, SearchPlaceholderKey = "upd.search_ph", Keep = _filter == "all" ? [] : [("f", _filter)] },
            new FilterChips("upd.filter",
                new CountChip(With("all"), "upd.f_all", c.All, _filter == "all"), new CountChip(With("security"), "upd.f_security", c.Security, _filter == "security"),
                new CountChip(With("kernel"), "upd.f_kernel", c.Kernel, _filter == "kernel"), new CountChip(With("normal"), "upd.f_normal", c.Normal, _filter == "normal"))).Class("table-bar-head");
    }

    private static readonly Column<UpdateRow>[] Columns =
    [
        new("upd.col.package", static (ref Html h, UpdateRow r) => h.Text(r.Package.Name)) { Width = ColumnWidth.Medium },
        new("upd.col.kind", static (ref Html h, UpdateRow r) => Tags.Kind(ref h, r.Package.Kind)) { State = true },
        new("upd.col.installed", static (ref Html h, UpdateRow r) => h.Text(r.Package.Installed)) { From = ColumnFrom.L, PhoneHide = true },
        new("upd.col.new", static (ref Html h, UpdateRow r) => { h.Text("→ "); h.Open(Tag.B); h.Text(r.Package.New); h.Close(Tag.B); }) { From = ColumnFrom.M, OwnLine = true, Width = ColumnWidth.Medium },
        new("upd.col.size", static (ref Html h, UpdateRow r) => h.Text(r.Package.SizeKb > 0 ? Fmt.Kb(ref h, r.Package.SizeKb) : "–")) { End = true, From = ColumnFrom.L, PhoneHide = true },
        new("upd.col.source", static (ref Html h, UpdateRow r) => h.Text(r.Package.Source.Length > 0 ? r.Package.Source : "–")) { From = ColumnFrom.Xl, PhoneHide = true },
        new("upd.col.copy", static (ref Html h, UpdateRow r) => h.T("copy." + r.Copy.ToString().ToLowerInvariant() + "_s")) { From = ColumnFrom.L, PhoneHide = true },
    ];

    /// <summary>What is said of each machine above the table (the table's group head holds only its name, the count and the icons): its state, what is open, and how a copy is made.</summary>
    private IComponent Machines()
    {
        var rows = _list.Hosts.Select(h => (IComponent)ListRow.Of(h.Problem != HostProblem.None || h.State == HostState.Down ? "power" : h.State == HostState.Warn ? "alert" : "check-circle", h.State == HostState.Warn ? "warn" : "",
            new Text(h.Name),
            new Markup((ref Html w) =>
            {
                if (h.Problem != HostProblem.None) { w.T("upd.m_" + ProblemView.Word(h.Problem)); return; }
                if (h.State == HostState.Down) { w.T("upd.m_off"); return; }
                if (h.Open == 0) { w.T("upd.m_current"); return; }
                w.T("upd.m_open", ("n", h.Open.ToString(CultureInfo.InvariantCulture)), ("s", h.Security.ToString(CultureInfo.InvariantCulture)));
                if (h.Kernel) { w.Text(" · "); w.T("kind.kernel"); }
            }), null, false, null, [new Markup((ref Html w) => { w.Open(Tag.Span); w.Class("rm"u8); w.T("upd.copy_label"); w.Text(" "); w.T("copy." + h.Copy.ToString().ToLowerInvariant()); w.Close(Tag.Span); })]));
        return new Card("upd.machines", new RowList(rows) { Variant = ListVariant.Dense });
    }

    public override void Define(PageBody page)
    {
        page.Title("upd.title").Sub("upd.sub");
        if (_list.Machines.All.Count > 0) page.Add(new MachineBar(_list.Machines, "/updates"));
        if (_list.Machines.Failed) { page.Add(ProblemView.For(_list.Machines.Problem, _list.Machines.Selected is not null)); return; }
        var groups = _list.Hosts.Select(h => new TableGroup<UpdateRow>(h.Name, h.Packages.Select(p => new UpdateRow(h.HostId, h.Name, h.Copy, p)).ToList())
        {
            Count = h.Packages.Count,
            Actions = (ref Html w) =>
            {
                RowAction.Gap(ref w);
                if (h.State == HostState.Down) { RowAction.Gap(ref w); return; }
                RowAction.Link(ref w, "/soon/", "check", "", "act.check", "refresh");
            },
        }).ToList();
        var sel = new TableSelection<UpdateRow>("/soon/install", "pkg", static (ref Html h, UpdateRow r) => h.Set(Attr.Value, r.HostId + ":" + r.Package.Name),
            new BulkAction("act.install_copy", "install", "download", ButtonKind.Primary));
        page.Add(Machines());
        page.Add(new Table<UpdateRow>(new TableGroups<UpdateRow>(groups), Columns, "upd.none")
        {
            LabelKey = "upd.title", Explorer = true, Head = Bar(), Selection = _list.Counts.All > 0 ? sel : null,
            Actions = static (ref Html h, UpdateRow r) =>
            {
                RowAction.Gap(ref h);
                RowAction.Link(ref h, "/soon/", "install-one", "", "act.install_one", "download");
            },
            Foot = new Say("upd.shown", ("n", _list.Hosts.Sum(h => h.Packages.Count).ToString(CultureInfo.InvariantCulture)), ("all", _list.Counts.All.ToString(CultureInfo.InvariantCulture))),
        });
        if (_list.Counts.All > 0) page.Add(new ActionBar(null, null) { Pill = true, SelectionForm = sel.FormId, SelectionActions = sel.PillActions() });
    }
}
