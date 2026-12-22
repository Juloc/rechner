using System.Globalization;
using Base.Core;
using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// Every waiting update of the person, grouped by machine, one button per row and one for all (the owner's design of 22 December). The system packages of a machine are one row that leads to their table; its button asks first (<see cref="SystemInstallPage"/>), and "Update all" leaves them out.
/// While something runs the list reads itself again (the region, and without script a refresh).
/// </summary>
[Page("/updates", RechnerPermissions.Read)]
public sealed class UpdatesPage(ReadUpdateBoard read, StartUpdate start, StartAllUpdates all, SearchUpdates search) : Page
{
    private UpdateBoard _board = null!;
    private bool _canUpdate;

    public override async ValueTask Load(PageContext c)
    {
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
        var id = form.Get("id") ?? "";
        // system packages are never started from the list: the button leads to the question, which starts them
        if (id.StartsWith("system:", StringComparison.Ordinal))
            return c.Allows(RechnerPermissions.Update) ? PageResult.Redirect(SystemInstallPage.Address(id)) : PageResult.Fail(Error.Forbidden());
        var one = await c.Run(start, new UpdateOrder(id));
        return one.Ok ? PageResult.Redirect("/updates") : Answer(one.Error!);
    }

    // a refusal shows above the list; an id that is not theirs or a missing right is the usual answer
    internal static PageResult Answer(Error error) => error.Kind == ErrorKind.Conflict ? PageResult.Again(error) : PageResult.Fail(error);

    public override void Define(PageBody page)
    {
        // no page head on a wide screen: the head card says it all; the phone's bar says the title
        page.Title("upd.title").HeadInBar();
        if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
        if (_board.Machines.Failed) { page.Add(ProblemView.For(_board.Machines.Problem, false)); return; }
        var running = _board.Rows.Any(r => r.State == UpdateStates.Running);
        page.Add(new LiveRegion(UpdatesTicker.Region, "/updates/live", running ? UpdatesTicker.Stream : null, new BoardView(_board, _canUpdate)));
        // "Update all" leaves the system packages out: they are installed per machine, after their own question
        var startable = _board.Rows.Count(r => r.Kind != BoardRow.System && BoardRules.CanStart(r));
        if (!_canUpdate) return;
        var actions = new List<IComponent>();
        if (startable > 0)
        {
            page.Add(new Form("/updates", new HiddenField("all", "1")) { Id = "upd-all", Layout = "" });
            actions.Add(new Button("upd.all", ButtonKind.Primary) { FormId = "upd-all", IconName = "upload", Words = [("n", startable.ToString(CultureInfo.InvariantCulture))] });
        }
        page.Add(new Form("/updates", new HiddenField("search", "1")) { Id = "upd-search", Layout = "" });
        // with nothing to start, "Check for updates" is the button itself, not a lone "⋮"
        actions.Add(SearchButton("upd-search", alone: actions.Count == 0));
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    /// <summary>"Check for updates": behind the "⋮" of the page's actions, or (<paramref name="alone"/>) the one button.</summary>
    internal static Button SearchButton(string form, bool alone = false) => new("upd.search_now", alone ? ButtonKind.Primary : ButtonKind.Quiet) { FormId = form, IconName = "refresh", InMenu = !alone };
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
    }

    public override IComponent Define() => new BoardView(_board, _canUpdate);
}
