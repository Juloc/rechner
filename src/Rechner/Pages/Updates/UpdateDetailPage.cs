using System.Globalization;
using Base.Core;
using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// One update: its head with the ring, what is new (the notes of its version), its five steps live (all lines from the start; the timeline asks this app's own server) and what keeps it safe; in the pill the button and "Skip". The system packages of a machine show their table instead
/// (search, kind), the steps while and after an install, and the button that leads to the question (<see cref="SystemInstallPage"/>).
/// </summary>
[Page("/updates/{id}", RechnerPermissions.Read)]
public sealed class UpdateDetailPage(ReadUpdate read, StartUpdate start, SkipUpdate skip, UnskipUpdate unskip, SearchUpdates search, TimeProvider time, TextCatalog texts) : Page
{
    private UpdateDetail _detail = null!;
    private Words _words;
    private string _id = "", _search = "", _filter = "all";
    private bool _canUpdate, _all;

    public override async ValueTask Load(PageContext c)
    {
        _canUpdate = c.Allows(RechnerPermissions.Update);
        _words = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage));
        _id = c.Route("id") ?? "";
        _search = (c.Query("q") ?? "").Trim();
        if (_search.Length > 100) _search = _search[..100];
        _filter = UpdateRules.FilterKey(c.Query("f"));
        _all = c.Query("all") == "1";
        var result = await c.Run(read, new UpdateDetailQuery(_id, _filter, _search));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _detail = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (form.Get("search") == "1")
        {
            var looked = await c.Run(search, default);
            return looked.Ok ? PageResult.Redirect("/updates/" + id, "upd.searched") : UpdatesPage.Answer(looked.Error!);
        }
        if (form.Get("skip") == "1")
        {
            var put = await c.Run(skip, new SkipInput(id, form.Get("mark") ?? ""));
            return put.Ok ? PageResult.Redirect("/updates") : UpdatesPage.Answer(put.Error!);
        }
        if (form.Get("unskip") == "1")
        {
            var back = await c.Run(unskip, id);
            return back.Ok ? PageResult.Redirect("/updates/" + id) : UpdatesPage.Answer(back.Error!);
        }
        if (id.StartsWith("system:", StringComparison.Ordinal))
            return c.Allows(RechnerPermissions.Update) ? PageResult.Redirect(SystemInstallPage.Address(id)) : PageResult.Fail(Error.Forbidden());
        var one = await c.Run(start, new UpdateOrder(id, form.Get("skipped") == "1"));
        return one.Ok ? PageResult.Redirect("/updates/" + id) : UpdatesPage.Answer(one.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Back("/updates");
        // as the draft has them; a long name in the phone's bar is written smaller before it is cut, so both keys keep their place
        page.LargeHeadings().FitBarTitle();
        if (_detail.Row is not { } row)
        {
            page.Title("upd.title");
            page.Add(_detail.Problem != HostProblem.None ? ProblemView.For(_detail.Problem, false) : BoardView.SourceNotice(_detail.Source));
            return;
        }
        // no page head on a wide screen: the head card says it, the way back stands above it; on a phone the bar has both
        page.Add(new BackLink("/updates", "upd.back") { WideOnly = true });
        if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
        if (row.Kind == BoardRow.System) { SystemPackages(page, row); return; }
        page.TitleOf(row.Kind == UpdateStates.Agent ? _words["upd.agent"] : row.Name).HeadInBar();
        var head = new HeadCard(row);
        var running = row.State == UpdateStates.Running;
        page.Add(running ? new LiveRegion(UpdatesTicker.Region, "/updates/head?id=" + Uri.EscapeDataString(row.Id), UpdatesTicker.Stream, head) : head);
        page.Add(new NotesCard(row));
        page.Add(Flow(row, time));
        page.Add(new Card("upd.safety", new SafetyNet(row)));
        // no button yet: one quiet line where the button would be
        if (row is { State: UpdateStates.Ready, Startable: false }) page.Add(new Muted(new Say("err.upd.not_yet")));
        if (!_canUpdate) return;
        var actions = new List<IComponent>();
        if (running) actions.Add(UpdatesPage.RunningKey("/updates/" + row.Id, row.Job is { } job ? BoardRules.ProgressOf(job).Percent : 0));
        else if (BoardRules.CanTry(row))
        {
            // a page that shows the update as skipped says so, so the start is not refused as a stale one
            page.Add(new Form("/updates/" + row.Id, [.. _detail.Skipped ? [new HiddenField("skipped", "1")] : Array.Empty<IComponent>()]) { Id = "upd-go", Layout = "" });
            actions.Add(row.State == UpdateStates.Ready
                ? new Button("upd.button_one", ButtonKind.Primary) { FormId = "upd-go", IconName = "upload", Words = [("name", BoardView.DisplayName(_words, row.Kind, row.Name))] }
                : new Button("upd.again", ButtonKind.Primary) { FormId = "upd-go", IconName = "upload" });
        }
        Actions(page, row, actions);
    }

    // the steps follow the run with the head, in the same moment
    private static IComponent Flow(BoardRow row, TimeProvider time)
    {
        var card = FlowCard(row, time);
        return row.State == UpdateStates.Running
            ? new LiveRegion(UpdatesTicker.Region, "/updates/flow?id=" + Uri.EscapeDataString(row.Id), UpdatesTicker.Stream, card)
            : card;
    }

    internal static Card FlowCard(BoardRow row, TimeProvider time, bool part = false) => new("upd.flow", new Timeline(row, "/updates/" + row.Id + "/steps", time.GetUtcNow(), part));

    // beside the page's main key: skip this version, or show a skipped one again
    private void Actions(PageBody page, BoardRow row, List<IComponent> actions)
    {
        if (_detail.Skipped)
        {
            page.Add(new Form("/updates/" + row.Id, new HiddenField("unskip", "1")) { Id = "upd-skip", Layout = "" });
            actions.Add(new Button("upd.show_again", ButtonKind.Quiet) { FormId = "upd-skip", IconName = "refund" });
        }
        else if (SkipRules.CanSkip(row))
        {
            page.Add(new Form("/updates/" + row.Id, new HiddenField("skip", "1"), new HiddenField("mark", row.Mark)) { Id = "upd-skip", Layout = "" });
            actions.Add(new Button("upd.skip", ButtonKind.Quiet) { FormId = "upd-skip", IconName = "skip-next" });
        }
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    // what is new, first on the page; an update without notes has no card
    private sealed class NotesCard(BoardRow row) : IComponent
    {
        public void Write(ref Html h)
        {
            var w = new Words(h.Texts);
            NotesView.Of(ref h, w, row, w.With("upd.news_in", ("to", row.To ?? "")))?.Write(ref h);
        }
    }

    private sealed class News(IReadOnlyList<string> lines) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul);
            foreach (var line in lines) { h.Open(Tag.Li); h.Text(line); h.Close(Tag.Li); }
            h.Close(Tag.Ul);
        }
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
                _ => (new Say(new Words(h.Texts).Key(row.Name, "upd.safe_sys_before")), new Say("upd.safe_sys_wrong")),
            };
            var facts = new List<(string, IComponent)> { ("upd.safe_before", before), ("upd.safe_wrong", wrong) };
            // size and time only when a source says them
            if (row.SizeBytes is > 0 and var size) facts.Add(("upd.safe_size", new Markup((ref Html h) => h.Bytes(size))));
            if (BoardRules.About(new Words(h.Texts), row.Seconds) is { } about) facts.Add(("upd.safe_time", new Text(about)));
            new Facts([.. facts]).Write(ref h);
        }
    }

    // the timeline with the words of this person
    // In the part a running timeline is written as at rest: the base's running one carries a page refresh for a browser without script, and the script would put that into the page, which then reloads a few seconds after the last answer.
    private sealed class Timeline(BoardRow row, string poll, DateTimeOffset now, bool part) : IComponent
    {
        public void Write(ref Html h)
        {
            var view = BoardRules.Timeline(row, row.Job, new Words(h.Texts), now);
            if (part && view.State == "running") view = new StepTimelineView("ready", view.Steps, view.Result);
            new StepTimeline(view, poll) { Live = false }.Write(ref h);
        }
    }

    // when the package lists were last read: a warning when that is long ago; beside it that the machine does not let Rechner refresh them
    private sealed class Lists(HostUpdates host, string system, bool denied) : IComponent
    {
        public void Write(ref Html h)
        {
            var w = new Words(h.Texts);
            if (host.ListsOld) Notice.Warn(new Text(w.With("upd.search_first", ("why", BoardView.Old(ref h, w, host.ListsCheckedAt))))).Write(ref h);
            else if (host.ListsCheckedAt is { } at) new Muted(new Text(w.With(w.Key(system, "upd.lists_checked"), ("time", BoardView.Day(ref h, w, at))))).Write(ref h);
            if (denied) new Muted(new Text(w.For(system, "upd.refresh_denied"))).Write(ref h);
        }
    }

    // ---- the system packages of one machine ------------------------------------------------------------------------------------------------------

    private const int FirstRows = 20;

    private string With(string filter, bool all = false)
    {
        var query = new List<string>();
        if (filter != "all") query.Add("f=" + filter);
        if (_search.Length > 0) query.Add("q=" + Uri.EscapeDataString(_search));
        if (all) query.Add("all=1");
        return "/updates/" + _id + (query.Count > 0 ? "?" + string.Join('&', query) : "") + "#pakete";
    }

    private IComponent Bar(string system)
    {
        var c = _detail.Counts!;
        return new El(Tag.Div,
            new Toolbar(_words.Key(system, "upd.search"), "/updates/" + _id + "#pakete") { SearchValue = _search, SearchPlaceholderKey = _words.Key(system, "upd.search_ph"), Keep = _filter == "all" ? [] : [("f", _filter)] },
            new FilterChips("upd.filter",
                new CountChip(With("all"), "upd.f_all", c.All, _filter == "all"), new CountChip(With("security"), "upd.f_security", c.Security, _filter == "security"),
                new CountChip(With("kernel"), "upd.f_kernel", c.Kernel, _filter == "kernel"), new CountChip(With("normal"), "upd.f_normal", c.Normal, _filter == "normal"))).Class("table-bar-head");
    }

    private Column<PackageUpdate>[] Columns(string system) =>
    [
        new(_words.Key(system, "upd.col.package"), static (ref Html h, PackageUpdate p) => h.Text(p.Name)) { Width = ColumnWidth.Medium },
        new("upd.col.new", static (ref Html h, PackageUpdate p) => { h.Text("\u2192 "); h.Open(Tag.B); h.Text(p.New); h.Close(Tag.B); }) { OwnLine = true, Width = ColumnWidth.Medium, PhoneOrder = 1 },
        new("upd.col.kind", static (ref Html h, PackageUpdate p) => Tags.Kind(ref h, p.Kind)) { PhoneOrder = 2 },
        new("upd.col.installed", static (ref Html h, PackageUpdate p) => h.Text(p.Installed)) { From = ColumnFrom.L, PhoneHide = true },
        new("upd.col.size", static (ref Html h, PackageUpdate p) => h.Text(p.SizeKb > 0 ? Fmt.Kb(ref h, p.SizeKb) : "\u2013")) { End = true, From = ColumnFrom.L, PhoneHide = true },
        new("upd.col.source", static (ref Html h, PackageUpdate p) => h.Text(p.Source.Length > 0 ? p.Source : "\u2013")) { From = ColumnFrom.Xl, PhoneHide = true },
    ];

    private void SystemPackages(PageBody page, BoardRow row)
    {
        page.SearchInPage();      // a phone has the search as a field above the table
        var host = _detail.Host!;
        page.TitleOf(BoardView.DisplayName(_words, row.Kind, row.Name)).HeadInBar();
        var running = row.State == UpdateStates.Running;
        var head = new HeadCard(row);
        page.Add(running ? new LiveRegion(UpdatesTicker.Region, "/updates/head?id=" + Uri.EscapeDataString(row.Id), UpdatesTicker.Stream, head) : head);
        if (_detail.Problem != HostProblem.None) { page.Add(ProblemView.For(_detail.Problem, true)); return; }
        if (host.Broken && !running) page.Add(Notice.Warn(host.Unsettled ? "err.sys.checking" : "err.sys.broken"));
        var past = row.Job is not null && (running || row.Job.Outcome == RunStates.Done);
        if (!past && SystemInstallPage.Blocked(_detail, row.Name, _words) is { } blocked) page.Add(blocked);
        // said from the start of a run that brings a restart, so nothing moves when it ends
        if (past && row.Restart) page.Add(new Muted("sys.old_libs"));
        if (_detail.Blind) page.Add(new Muted("sys.blind"));
        if (row is { Job.Outcome: RunStates.Done or RunStates.Unknown } && host.AuditUnknown) page.Add(new Muted("sys.no_audit"));
        if (host.Guests && !running) page.Add(Notice.Warn("sys.q_guests"));
        page.Add(new Lists(host, row.Name, _detail.RefreshDenied));
        if (Contents(_words, _detail.Whole!, row) is { } lines) page.Add(new Card("upd.contents", new News(lines)));
        if (row.Job is not null || row.Startable) page.Add(Flow(row, time));
        page.Add(new Card("upd.safety", new SafetyNet(row)));
        var all = _all || _search.Length > 0 || host.Packages.Count <= FirstRows;
        var key = (string k) => _words.Key(row.Name, k);
        var table = new Table<PackageUpdate>(all ? host.Packages : [.. host.Packages.Take(FirstRows)], Columns(row.Name), host.Broken ? "upd.sys_broken" : host.ListsOld ? key("upd.none_old") : "upd.none")
        {
            LabelKey = "upd.system", Explorer = true, Head = Bar(row.Name),
            Foot = new Say(key("upd.shown"), ("n", (all ? host.Packages.Count : FirstRows).ToString(CultureInfo.InvariantCulture)), ("all", _detail.Counts!.All.ToString(CultureInfo.InvariantCulture))),
        };
        // the first rows, the rest behind one link; the whole part is what a filter or a search swaps in place (UpdatesPage.js), and where the page opens without script
        var part = new El(Tag.Div, table).Set(Attr.Id, "pakete");
        if (!all) part.Add(new LinkButton(With(_filter, true), "upd.pkg_all", ButtonKind.Quiet) { Words = [("n", host.Packages.Count.ToString(CultureInfo.InvariantCulture))] });
        page.Add(part);
        if (!_canUpdate) return;
        var actions = new List<IComponent>();
        if (running) actions.Add(UpdatesPage.RunningKey("/updates/" + row.Id, row.Job is { } job ? BoardRules.ProgressOf(job).Percent : 0));
        if (row.Broken && !_detail.Wait) actions.Add(new LinkButton(SystemRepairPage.Address(row.Id), "sys.repair", ButtonKind.Primary) { IconName = "upload" });
        if (host.ListsOld && !running)
        {
            page.Add(new Form("/updates/" + row.Id, new HiddenField("search", "1")) { Id = "upd-search", Layout = "" });
            actions.Add(new Button("upd.search_now", ButtonKind.Primary) { FormId = "upd-search", IconName = "refresh" });
        }
        if (BoardRules.CanTry(row))
        {
            var go = row.State is UpdateStates.Failed or UpdateStates.Unknown ? "upd.again" : "upd.button_one";
            actions.Add(new LinkButton(SystemInstallPage.Address(row.Id), go, ButtonKind.Primary) { IconName = "upload", Words = [("name", BoardView.DisplayName(_words, row.Kind, row.Name))] });
        }
        Actions(page, row, actions);
    }

    // what the package list itself says: the first names, how many close a security hole, a new kernel
    private static List<string>? Contents(Words w, HostUpdates host, BoardRow row)
    {
        if (host.Packages.Count == 0) return null;
        var names = string.Join(", ", host.Packages.Take(3).Select(p => p.Name));
        var more = host.Packages.Count - 3;
        var lines = new List<string> { more > 0 ? w.With("upd.news_more", ("names", names), ("n", more.ToString(CultureInfo.InvariantCulture))) : names };
        if (host.Security > 0) lines.Add(w.With(host.Security == 1 ? "upd.why_security_one" : "upd.why_security", ("n", host.Security.ToString(CultureInfo.InvariantCulture))));
        if (row.Restart) lines.Add(w["upd.news_kernel"]);
        return lines;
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

/// <summary>The steps again while the update runs, for the region of the page.</summary>
[Part("/updates/flow", RechnerPermissions.Read)]
public sealed class UpdateFlowPart(ReadUpdate read, TimeProvider time) : Base.Ui.Part
{
    private BoardRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new UpdateDetailQuery(c.Query("id") ?? ""));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Row is not { } row) { c.Fail(Error.NotFound()); return; }
        _row = row;
    }

    public override IComponent Define() => UpdateDetailPage.FlowCard(_row, time, part: true);
}
