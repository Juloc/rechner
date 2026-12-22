using System.Globalization;
using Base.Core;
using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// One update: its head with the ring, its five steps live (all lines from the start; the timeline asks this app's own server) and what keeps it safe; the button in the pill. The system packages of a machine show their table instead
/// (search, kind), the steps while and after an install, and the button that leads to the question (<see cref="SystemInstallPage"/>).
/// </summary>
[Page("/updates/{id}", RechnerPermissions.Read)]
public sealed class UpdateDetailPage(ReadUpdate read, StartUpdate start, TimeProvider time) : Page
{
    private UpdateDetail _detail = null!;
    private string _id = "", _search = "", _filter = "all";
    private bool _canUpdate;

    public override async ValueTask Load(PageContext c)
    {
        _canUpdate = c.Allows(RechnerPermissions.Update);
        _id = c.Route("id") ?? "";
        _search = (c.Query("q") ?? "").Trim();
        if (_search.Length > 100) _search = _search[..100];
        _filter = UpdateRules.FilterKey(c.Query("f"));
        var result = await c.Run(read, new UpdateDetailQuery(_id, _filter, _search));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _detail = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (id.StartsWith("system:", StringComparison.Ordinal))
            return c.Allows(RechnerPermissions.Update) ? PageResult.Redirect(SystemInstallPage.Address(id)) : PageResult.Fail(Error.Forbidden());
        var one = await c.Run(start, id);
        return one.Ok ? PageResult.Redirect("/updates/" + id) : UpdatesPage.Answer(one.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Back("/updates");
        if (_detail.Row is not { } row)
        {
            page.Title("upd.title");
            page.Add(_detail.Problem != HostProblem.None ? ProblemView.For(_detail.Problem, false) : BoardView.SourceNotice(_detail.Source));
            return;
        }
        if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
        if (row.Kind == BoardRow.System) { SystemPackages(page, row); return; }
        page.TitleOf(row.Name);
        var head = new HeadCard(row);
        var running = row.State == UpdateStates.Running;
        page.Add(running ? new LiveRegion(UpdatesTicker.Region, "/updates/head?id=" + Uri.EscapeDataString(row.Id), UpdatesTicker.Stream, head) : head);
        page.Add(new Card("upd.flow", new Timeline(row, "/updates/" + row.Id + "/steps", time.GetUtcNow())));
        if (row.Kind is UpdateStates.Agent or UpdateStates.App) page.Add(new Card("upd.safety", new SafetyNet(row)));
        if (!_canUpdate || !BoardRules.CanTry(row)) return;
        page.Add(new Form("/updates/" + row.Id) { Id = "upd-go", Layout = "" });
        page.Add(new ActionBar(null, null, new Button(row.State == UpdateStates.Ready ? "updaterow.go" : "upd.again", ButtonKind.Primary) { FormId = "upd-go", IconName = "upload" }) { Pill = true });
    }

    // what is kept before the update and what happens when it goes wrong; only what is true of each kind
    private sealed class SafetyNet(BoardRow row) : IComponent
    {
        public void Write(ref Html h)
        {
            var from = ("from", row.From ?? "");
            var (before, wrong) = row.Kind switch
            {
                UpdateStates.App => (new Say("upd.safe_app_before", from), new Say("upd.safe_app_wrong", from)),
                UpdateStates.Agent => (new Say("upd.safe_agent_before"), new Say("upd.safe_agent_wrong")),
                _ => (new Say("upd.safe_sys_before"), new Say("upd.safe_sys_wrong")),
            };
            new Facts(("upd.safe_before", before), ("upd.safe_wrong", wrong)).Write(ref h);
        }
    }

    // the timeline with the words of this person; an install of system packages measures no time per step (app.css: untimed)
    private sealed class Timeline(BoardRow row, string poll, DateTimeOffset now) : IComponent
    {
        public void Write(ref Html h)
        {
            var timeline = new StepTimeline(BoardRules.Timeline(row, row.Job, new Words(h.Texts), now), poll);
            if (row.Kind != BoardRow.System) { timeline.Write(ref h); return; }
            h.Open(Tag.Div); h.Class("untimed"u8);
            timeline.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    // when the package lists were last read: a warning when that is long ago; beside it that the machine does not let Rechner refresh them
    private sealed class Lists(HostUpdates host, bool denied) : IComponent
    {
        public void Write(ref Html h)
        {
            var w = new Words(h.Texts);
            if (host.ListsOld) Notice.Warn(new Text(BoardView.OldLists(ref h, w, host.ListsCheckedAt))).Write(ref h);
            else if (host.ListsCheckedAt is { } at) { h.Open(Tag.P); h.Class("muted"u8); h.Text(w.With("upd.lists_checked", ("time", h.StampText(at)))); h.Close(Tag.P); }
            if (denied) { h.Open(Tag.P); h.Class("muted"u8); h.Text(w["upd.refresh_denied"]); h.Close(Tag.P); }
        }
    }

    // ---- the system packages of one machine ------------------------------------------------------------------------------------------------------

    private string With(string filter) => "/updates/" + _id + (filter == "all" ? "" : "?f=" + filter) + (_search.Length > 0 ? (filter == "all" ? "?" : "&") + "q=" + Uri.EscapeDataString(_search) : "");

    private IComponent Bar()
    {
        var c = _detail.Counts!;
        return new El(Tag.Div,
            new Toolbar("upd.search", "/updates/" + _id) { SearchValue = _search, SearchPlaceholderKey = "upd.search_ph", Keep = _filter == "all" ? [] : [("f", _filter)] },
            new FilterChips("upd.filter",
                new CountChip(With("all"), "upd.f_all", c.All, _filter == "all"), new CountChip(With("security"), "upd.f_security", c.Security, _filter == "security"),
                new CountChip(With("kernel"), "upd.f_kernel", c.Kernel, _filter == "kernel"), new CountChip(With("normal"), "upd.f_normal", c.Normal, _filter == "normal"))).Class("table-bar-head");
    }

    private static readonly Column<PackageUpdate>[] Columns =
    [
        new("upd.col.package", static (ref Html h, PackageUpdate p) => h.Text(p.Name)) { Width = ColumnWidth.Medium },
        new("upd.col.kind", static (ref Html h, PackageUpdate p) => Tags.Kind(ref h, p.Kind)) { State = true },
        new("upd.col.installed", static (ref Html h, PackageUpdate p) => h.Text(p.Installed)) { From = ColumnFrom.L, PhoneHide = true },
        new("upd.col.new", static (ref Html h, PackageUpdate p) => { h.Text("\u2192 "); h.Open(Tag.B); h.Text(p.New); h.Close(Tag.B); }) { From = ColumnFrom.M, OwnLine = true, Width = ColumnWidth.Medium },
        new("upd.col.size", static (ref Html h, PackageUpdate p) => h.Text(p.SizeKb > 0 ? Fmt.Kb(ref h, p.SizeKb) : "\u2013")) { End = true, From = ColumnFrom.L, PhoneHide = true },
        new("upd.col.source", static (ref Html h, PackageUpdate p) => h.Text(p.Source.Length > 0 ? p.Source : "\u2013")) { From = ColumnFrom.Xl, PhoneHide = true },
    ];

    private void SystemPackages(PageBody page, BoardRow row)
    {
        var host = _detail.Host!;
        page.Title("upd.system");
        var running = row.State == UpdateStates.Running;
        var head = new HeadCard(row, ring: row.Job is not null);
        page.Add(running ? new LiveRegion(UpdatesTicker.Region, "/updates/head?id=" + Uri.EscapeDataString(row.Id), UpdatesTicker.Stream, head) : head);
        if (row.Job is not null) page.Add(new Card("upd.flow", new Timeline(row, "/updates/" + row.Id + "/steps", time.GetUtcNow())));
        if (_detail.Problem != HostProblem.None) { page.Add(ProblemView.For(_detail.Problem, true)); return; }
        if (host.Broken && !running) page.Add(Notice.Warn("err.sys.broken"));
        page.Add(new Lists(host, _detail.RefreshDenied));
        page.Add(new Card("upd.safety", new SafetyNet(row)));
        page.Add(new Table<PackageUpdate>(host.Packages, Columns, host.Broken ? "upd.sys_broken" : host.ListsOld ? "upd.none_old" : "upd.none")
        {
            LabelKey = "upd.system", Explorer = true, Head = Bar(),
            Foot = new Say("upd.shown", ("n", host.Packages.Count.ToString(CultureInfo.InvariantCulture)), ("all", _detail.Counts!.All.ToString(CultureInfo.InvariantCulture))),
        });
        if (_canUpdate && BoardRules.CanTry(row))
            page.Add(new ActionBar(null, null, new LinkButton(SystemInstallPage.Address(row.Id), row.State == UpdateStates.Failed ? "upd.again" : "upd.sys_go", ButtonKind.Primary) { IconName = "upload" }) { Pill = true });
    }
}

/// <summary>The head again while the update runs (the ring follows), for the region of the page.</summary>
[Part("/updates/head", RechnerPermissions.Read)]
public sealed class UpdateHeadPart(ReadUpdate read) : Base.Ui.Part
{
    private BoardRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new UpdateDetailQuery(c.Query("id") ?? ""));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Row is not { } row) { c.Fail(Error.NotFound()); return; }
        _row = row;
    }

    public override IComponent Define() => new HeadCard(_row);
}
