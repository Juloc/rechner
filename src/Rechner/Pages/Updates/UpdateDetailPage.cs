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
    private bool _canUpdate, _all, _searched;

    public override async ValueTask Load(PageContext c)
    {
        _canUpdate = c.Allows(RechnerPermissions.Update);
        _words = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage));
        _id = c.Route("id") ?? "";
        _search = (c.Query("q") ?? "").Trim();
        if (_search.Length > 100) _search = _search[..100];
        _filter = UpdateRules.FilterKey(c.Query("f"));
        _all = c.Query("all") == "1";
        _searched = c.Query("searched") == "1";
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
            return looked.Ok ? PageResult.Redirect("/updates/" + id + "?searched=1", "upd.searched") : UpdatesPage.Answer(looked.Error!);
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
        if (row.Kind == BoardRow.System) { SystemPackages(page, row); return; }
        page.TitleOf(row.Kind == UpdateStates.Agent ? _words["upd.agent"] : row.Name).HeadInBar();
        Top(page, row);
        page.Add(new NotesCard(row));
        page.Add(new SwapPart(FlowPart, Flow(row, time)));
        page.Add(new Card("upd.safety", new SafetyNet(row)));
        // no button yet: one quiet line where the button would be
        if (row is { State: UpdateStates.Ready, Startable: false }) page.Add(new Muted(new Say("err.upd.not_yet")));
        Keys(page);
    }

    /// <summary>The parts of this page a press exchanges: the head, the steps, what the package lists say and the table.</summary>
    internal const string TopPart = "upd-top", FlowPart = "upd-flow", ListsPart = "upd-lists", TablePart = "upd-table";

    // the head card; while it runs a region, so the ring follows
    private void Top(PageBody page, BoardRow row)
    {
        var head = new HeadCard(row);
        IComponent live = row.State == UpdateStates.Running ? new LiveRegion(UpdatesTicker.Region, "/updates/head?id=" + Uri.EscapeDataString(row.Id), UpdatesTicker.Stream, head) : head;
        page.Add(new SwapPart(TopPart, Form.Problem is { } problem ? [Notice.Danger(new ProblemText(problem)), live] : [live]));
    }

    // the page's keys, in its action bar
    private void Keys(PageBody page)
    {
        if (_canUpdate && DetailKeys.Of(_detail, _searched) is { Count: > 0 } keys) page.Add(new ActionBar(null, null, [.. keys]) { Pill = true });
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
        Top(page, row);
        // a machine that cannot be asked has no key
        if (_detail.Problem != HostProblem.None) { page.Add(ProblemView.For(_detail.Problem, true)); return; }
        var notes = new List<IComponent>();
        if (host.Broken && !running) notes.Add(Notice.Warn(host.Unsettled ? "err.sys.checking" : "err.sys.broken"));
        var past = row.Job is not null && (running || row.Job.Outcome == RunStates.Done);
        if (!past && SystemInstallPage.Blocked(_detail, row.Name, _words) is { } blocked) notes.Add(blocked);
        // said from the start of a run that brings a restart, so nothing moves when it ends
        if (past && row.Restart) notes.Add(new Muted("sys.old_libs"));
        if (_detail.Blind) notes.Add(new Muted("sys.blind"));
        if (row is { Job.Outcome: RunStates.Done or RunStates.Unknown } && host.AuditUnknown) notes.Add(new Muted("sys.no_audit"));
        if (host.Guests && !running) notes.Add(Notice.Warn("sys.q_guests"));
        notes.Add(new Lists(host, row.Name, _detail.RefreshDenied));
        page.Add(new SwapPart(ListsPart, [.. notes]));
        if (Contents(_words, _detail.Whole!, row) is { } lines) page.Add(new Card("upd.contents", new News(lines)));
        page.Add(new SwapPart(FlowPart, row.Job is not null || row.Startable ? [Flow(row, time)] : []));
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
        page.Add(new SwapPart(TablePart, part));
        Keys(page);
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

/// <summary>The main key of the page of one update again while it runs: it stands in the action bar, outside the regions.</summary>
[Part("/updates/detail-keys", RechnerPermissions.Update)]
public sealed class UpdateKeysPart(ReadUpdate read) : Base.Ui.Part
{
    private UpdateDetail _detail = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new UpdateDetailQuery(c.Query("id") ?? ""));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        // what cannot be read says nothing about the run: the key stays as it is and asks again
        if (result.Value.Row is null || result.Value.Problem != HostProblem.None) { c.Fail(Error.NotFound()); return; }
        _detail = result.Value;
    }

    public override IComponent Define() => new El(Tag.Div, DetailKeys.Main(_detail) ?? DetailKeys.Go(_detail, "updaterow.go", JobKeyState.Done(), null));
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

/// <summary>
/// The keys of the page of one update, for its action bar: update or try again (a system one asks first), repair, check for updates, and skip or show again. Every key shows its job in itself; their ids stay the same in every state.
/// </summary>
internal static class DetailKeys
{
    private static readonly string[] Run = [UpdateDetailPage.TopPart, UpdateDetailPage.FlowPart],
        Look = [UpdateDetailPage.TopPart, UpdateDetailPage.ListsPart, UpdateDetailPage.TablePart, UpdateDetailPage.FlowPart];

    private static string Address(BoardRow row) => "/updates/" + row.Id;

    /// <summary>The key that starts the update or repairs; the same id for both, so the one that started is found again while it runs.</summary>
    public static JobKey Go(UpdateDetail detail, string label, JobKeyState state, string? question)
    {
        var row = detail.Row!;
        return new(Address(row), label)
        {
            Id = "det-go", Kind = ButtonKind.Primary, Parts = Run, State = state, Question = question,
            // a page that shows the update as skipped says so, so the start is not refused as a stale one
            Fields = detail.Skipped ? [("skipped", "1")] : [],
            Source = "/updates/detail-keys?id=" + Uri.EscapeDataString(row.Id), Stream = UpdatesTicker.Stream, Region = UpdatesTicker.Region,
        };
    }

    public static JobKey? Main(UpdateDetail detail)
    {
        var row = detail.Row!;
        var install = row.Kind == BoardRow.System ? SystemInstallPage.Address(row.Id) : null;
        if (install is not null && row.Broken && !detail.Wait) return Go(detail, "sys.repair", JobKeyState.Ready, SystemRepairPage.Address(row.Id));
        if (row.State == UpdateStates.Running) return Go(detail, "updaterow.go", BoardRules.RunningState(row), install);
        if (BoardRules.CanTry(row)) return Go(detail, row.State == UpdateStates.Ready ? "updaterow.go" : "upd.again", JobKeyState.Ready, install);
        if (row.State == UpdateStates.Done) return Go(detail, "updaterow.go", JobKeyState.Done(), install);
        return row.State is UpdateStates.PutBack or UpdateStates.Failed ? Go(detail, "updaterow.go", JobKeyState.RolledBack(row.State == UpdateStates.PutBack ? "upd.short_put_back" : "upd.short_failed"), install) : null;
    }

    public static List<JobKey> Of(UpdateDetail detail, bool searched)
    {
        var keys = new List<JobKey>();
        // a machine that cannot be asked has no key
        if (detail.Row is not { } row || detail.Problem != HostProblem.None) return keys;
        var running = row.State == UpdateStates.Running;
        // old lists: look again; after a look the key stays and says done, also when the lists are fresh now
        if (row.Kind == BoardRow.System && detail.Host is { } host && !running && (host.ListsOld || searched))
            keys.Add(new JobKey(Address(row), "upd.search_now") { Id = "det-search", IconName = "search", Kind = ButtonKind.Primary, Parts = Look, Fields = [("search", "1")], State = searched ? JobKeyState.Done() : JobKeyState.Ready });
        if (Main(detail) is { } main) keys.Add(main);
        if (detail.Skipped)
            keys.Add(new JobKey(Address(row), "upd.show_again") { Id = "det-skip", IconName = "refund", Kind = ButtonKind.Quiet, Parts = Run, Fields = [("unskip", "1")] });
        // while it runs the skip key stays, locked: a key of the bar cannot go away in place
        else if (SkipRules.CanSkip(row) || running)
            keys.Add(new JobKey(Address(row), "upd.skip")
            {
                Id = "det-skip", IconName = "x", Kind = ButtonKind.Quiet, Parts = Run,
                Fields = running ? [] : [("skip", "1"), ("mark", row.Mark)], State = running ? JobKeyState.Locked("err.upd.running") : JobKeyState.Ready,
            });
        return keys;
    }
}
