using System.Globalization;
using Base.Core;
using Base.Ui;
using Base.Web;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Every waiting update of the person, grouped by machine, two keys per row (update, skip) and in the pill "Update all" and "Check for updates" (the owner's design of 22 December). The system packages of a machine are one row that leads to their table; its button asks first (<see cref="SystemInstallPage"/>), and "Update all" leaves them out.
/// While something runs the list reads itself again (the region, and without script a refresh).
/// </summary>
[Page("/updates", RechnerPermissions.Read)]
public sealed class UpdatesPage(ReadUpdateBoard read, StartUpdate start, StartAllUpdates all, SearchUpdates search, SkipUpdate skip, UnskipUpdate unskip, RepairRestart fix, TextCatalog texts) : Page
{
    private UpdateBoard _board = null!;
    private bool _canUpdate;
    private Words _words;

    public override async ValueTask Load(PageContext c)
    {
        _words = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage));
        _canUpdate = c.Allows(RechnerPermissions.Update);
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
            return skipped.Ok ? Back(form) : Answer(skipped.Error!);
        }
        if (form.Get("unskip") is { Length: > 0 } back)
        {
            var shown = await c.Run(unskip, back);
            return shown.Ok ? Back(form) : Answer(shown.Error!);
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
    private static PageResult Back(FormData form)
    {
        var at = form.Get("at");
        var known = at is { Length: >= 2 and <= 4 } && at[0] == 'g' && (at[1..] is "a" or "s" || at[1..].All(char.IsAsciiDigit));
        return PageResult.Redirect(known ? "/updates#" + at : "/updates");
    }

    // a refusal shows above the list; an id that is not theirs or a missing right is the usual answer
    internal static PageResult Answer(Error error) => error.Kind == ErrorKind.Conflict ? PageResult.Again(error) : PageResult.Fail(error);

    public override void Define(PageBody page)
    {
        page.Title("upd.title");
        if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
        if (_board.Machines.Failed)
        {
            page.Add(ProblemView.For(_board.Machines.Problem, false));
            // the machine that restarts may be the one JulOS runs on: without script the page asks again
            if (_board.Restarting) page.Add(new NoScriptRefresh(5));
            return;
        }
        var view = new BoardView(_board, _canUpdate);
        var running = _board.Rows.Any(r => r.State == UpdateStates.Running);
        page.Add(new LiveRegion(UpdatesTicker.Region, "/updates/live", running || _board.Restarting ? UpdatesTicker.Stream : null, view));
        if (!_canUpdate) return;
        var actions = new List<IComponent>();
        if (running) actions.Add(RunningKey("/updates", view.Percent));
        else if (view.Startable > 0)
        {
            page.Add(new Form("/updates", new HiddenField("all", "1")) { Id = "upd-all", Layout = "" });
            actions.Add(new Button("upd.all", ButtonKind.Primary) { FormId = "upd-all", IconName = "refresh" });
        }
        page.Add(new Form("/updates", new HiddenField("search", "1")) { Id = "upd-search", Layout = "" });
        // both stand there, none behind a "⋮"; with nothing to start "Check for updates" is the main key
        actions.Add(new Button("upd.search_now", actions.Count == 0 ? ButtonKind.Primary : ButtonKind.Quiet) { FormId = "upd-search", IconName = "search" });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    /// <summary>"Running · 34 %" where the first key stands; it leads to the page it is on.</summary>
    internal static LinkButton RunningKey(string here, int percent) =>
        new(here, "upd.running_pct", ButtonKind.Primary) { IconName = "refresh", Words = [("n", percent.ToString(CultureInfo.InvariantCulture))] };
}

/// <summary>The list again, for the region of the page while something runs.</summary>
[Part("/updates/live", RechnerPermissions.Read)]
public sealed class UpdatesBoardPart(ReadUpdateBoard read) : Base.Ui.Part
{
    private UpdateBoard _board = null!;
    private bool _canUpdate;

    public override async ValueTask Load(PageContext c)
    {
        _canUpdate = c.Allows(RechnerPermissions.Update);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _board = result.Value;
        // while a restart runs a list that cannot be read is no answer: the script keeps the row it has and asks again
        if (_board.Machines.Failed && _board.Restarting) c.Fail(StartSystemUpdate.Refused("away"));
    }

    public override IComponent Define() => new BoardView(_board, _canUpdate, part: true);
}
