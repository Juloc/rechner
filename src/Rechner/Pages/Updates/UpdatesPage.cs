using Base.Core;
using Base.Ui;
using Base.Web;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Every waiting update of the person, grouped by machine, two keys per row (update, skip) and in the pill "Update all" and "Check for updates" (the owner's design of 22 December). The system packages of a machine are one row that leads to their table; its button asks first (<see cref="SystemInstallPage"/>), and "Update all" leaves them out.
/// Every key shows its job in itself and nothing reloads (JobKey, and a swap of the parts for skip). While something runs the list reads itself again (the region, and without script a refresh).
/// Its budget of HTML is larger than the usual 100 kB: every key is written with the words of all its states (so none of them moves anything), and a home with many apps has some twenty of them.
/// </summary>
[Page("/updates", RechnerPermissions.Read)]
[Budget(Kb = 170)]
public sealed class UpdatesPage(ReadUpdateBoard read, StartUpdate start, StartAllUpdates all, SearchUpdates search, SkipUpdate skip, UnskipUpdate unskip, RepairRestart fix, TimeProvider time) : Page
{
    private UpdateBoard _board = null!;
    private bool _canUpdate, _canAct;
    private DateTimeOffset _now;

    public override async ValueTask Load(PageContext c)
    {
        _now = time.GetUtcNow();
        _canUpdate = c.Allows(RechnerPermissions.Update);
        _canAct = c.Allows(RechnerPermissions.Act);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _board = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("search") == "1")
        {
            var looked = await c.Run(search, default);
            return looked.Ok ? PageResult.Redirect("/updates", "upd.searched") : Answer(looked.Error!);
        }
        if (form.Get("all") == "1")
        {
            var every = await c.Run(all, default);
            if (!every.Ok) return Answer(every.Error!);
            var done = every.Value;
            return done.Refused == 0 ? PageResult.Redirect("/updates", "upd.all_started")
                : PageResult.Redirect("/updates", "upd.all_refused", [("started", done.Started), ("refused", done.Refused)]);
        }
        if (form.Get("skip") is { Length: > 0 } put)
        {
            var skipped = await c.Run(skip, new SkipInput(put, form.Get("mark") ?? ""));
            return skipped.Ok ? Back(form, "upd.skip_done") : Answer(skipped.Error!);
        }
        if (form.Get("unskip") is { Length: > 0 } back)
        {
            var shown = await c.Run(unskip, back);
            return shown.Ok ? Back(form, "upd.unskip_done") : Answer(shown.Error!);
        }
        if (form.Get("fix") is { Length: > 0 } broken)
        {
            var mended = await c.Run(fix, broken);
            return mended.Ok ? Back(form) : Answer(mended.Error!);
        }
        var id = form.Get("id") ?? "";
        // system packages are never started from the list: the button leads to the question, which starts them
        if (id.StartsWith("system:", StringComparison.Ordinal))
            return c.Allows(RechnerPermissions.Update) ? PageResult.Redirect(SystemInstallPage.Address(id)) : PageResult.Fail(Error.Forbidden());
        var one = await c.Run(start, new UpdateOrder(id));
        return one.Ok ? Back(form) : Answer(one.Error!);
    }

    // back to the machine the key stands at: without script the page opens there (with script it keeps its exact place)
    private static PageResult Back(FormData form, string? notice = null)
    {
        var at = form.Get("at");
        var known = at is { Length: >= 2 and <= 4 } && at[0] == 'g' && (at[1..] is "a" or "s" || at[1..].All(char.IsAsciiDigit));
        return PageResult.Redirect(known ? "/updates#" + at : "/updates", notice);
    }

    // a refusal shows above the list; an id that is not theirs or a missing right is the usual answer
    internal static PageResult Answer(Error error) => error.Kind == ErrorKind.Conflict ? PageResult.Again(error) : PageResult.Fail(error);

    public override void Define(PageBody page)
    {
        page.Title("upd.title");
        var problem = Form.Problem is { } p ? Notice.Danger(new ProblemText(p)) : null;
        if (_board.Machines.Failed)
        {
            if (problem is not null) page.Add(problem);
            page.Add(ProblemView.For(_board.Machines.Problem, false));
            // the machine that restarts may be the one JulOS runs on: without script the page asks again
            if (_board.Restarting) page.Add(new NoScriptRefresh(5));
            return;
        }
        var view = new BoardView(_board, _canUpdate, canAct: _canAct);
        var running = _board.Rows.Any(r => r.State == UpdateStates.Running);
        var list = new LiveRegion(UpdatesTicker.Region, "/updates/live", running || _board.Restarting ? UpdatesTicker.Stream : null, view);
        // a press exchanges this part: what starts then brings the region with its stream
        page.Add(new SwapPart(BoardView.BoardPart, problem is null ? [list] : [problem, list]));
        if (!_canUpdate) return;
        // both stand there, none behind a "⋮"; with nothing to start "Check for updates" is the main key
        var all = HeadKeys.All(_board, _now);
        var look = HeadKeys.Search(all is null);
        page.Add(new ActionBar(null, null, all is null ? [look] : [all, look]) { Pill = true });
    }
}

/// <summary>
/// The two keys of the list's action bar, both showing their job themselves: "Update all agents" (its share and "3 of 7" over what it started, asked from <see cref="UpdatesKeysPart"/> while it runs, since it stands outside the list's region)
/// and "Check for updates" (ready again when the post is answered, so a second search is possible at once; the line "last looked" says that it happened).
/// </summary>
internal static class HeadKeys
{
    private static readonly string[] Parts = [BoardView.BoardPart];

    /// <param name="ended">The state when there is no key any more: the part that is asked answers one all the same, so the running key hears of its end.</param>
    public static JobKey? All(UpdateBoard board, DateTimeOffset now, JobKeyState? ended = null) => (BoardRules.AllState(board, now) ?? ended) is not { } state ? null : new JobKey("/updates", "upd.all")
    {
        Id = "upd-all", State = state, Fields = [("all", "1")], Kind = ButtonKind.Primary, Counts = true, Parts = Parts,
        Source = "/updates/keys", Stream = UpdatesTicker.Stream, Region = UpdatesTicker.Region,
    };

    public static JobKey Search(bool main) => new("/updates", "upd.search_now")
    {
        Id = "upd-search", IconName = "search", Fields = [("search", "1")], Kind = main ? ButtonKind.Primary : ButtonKind.Quiet, Parts = Parts,
    };
}

/// <summary>"Update all agents" again while it runs.</summary>
[Part("/updates/keys", RechnerPermissions.Update)]
public sealed class UpdatesKeysPart(ReadUpdateBoard read, TimeProvider time) : Base.Ui.Part
{
    private UpdateBoard _board = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _board = result.Value;
        // a list that cannot be read says nothing about the run: the key stays as it is and asks again
        if (_board.Machines.Failed) c.Fail(StartSystemUpdate.Refused("away"));
    }

    public override IComponent Define() => new El(Tag.Div, HeadKeys.All(_board, time.GetUtcNow(), JobKeyState.Done())!);
}

/// <summary>The list again, for the region of the page while something runs.</summary>
[Part("/updates/live", RechnerPermissions.Read)]
public sealed class UpdatesBoardPart(ReadUpdateBoard read) : Base.Ui.Part
{
    private UpdateBoard _board = null!;
    private bool _canUpdate, _canAct;

    public override async ValueTask Load(PageContext c)
    {
        _canUpdate = c.Allows(RechnerPermissions.Update);
        _canAct = c.Allows(RechnerPermissions.Act);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _board = result.Value;
        // while a restart runs a list that cannot be read is no answer: the script keeps the row it has and asks again
        if (_board.Machines.Failed && _board.Restarting) c.Fail(StartSystemUpdate.Refused("away"));
    }

    public override IComponent Define() => new BoardView(_board, _canUpdate, part: true, canAct: _canAct);
}
