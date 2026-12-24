using Base.Core;
using Base.Ui;
using Rechner.Updates;

namespace Rechner.Hosts;

/// <summary>
/// The first page (handover plan "Rechner Übersicht C"): the state in one line, what needs a person in the two columns "now" and "soon", four numbers and the machines. Line, columns and the state in the table all come from one rule
/// (<see cref="NeedsRules"/>). Without script every key is a form or a link; with script the keys answer in place and the page follows by itself.
/// </summary>
[Page("/", RechnerPermissions.Read)]
public sealed class OverviewPage(ReadOverview read, HostsTicker ticker, StartSystemUpdate start, LaterNeed later, ShowNeed show, RestartService restart) : Page
{
    private OverviewView? _view;

    public override async ValueTask Load(PageContext c) => _view = await OverviewView.Load(c, read, ticker);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var self = OverviewView.Address(c, "/");
        if (c.Query("undo") is { Length: > 0 } undo)
        {
            var back = await c.Run(show, undo);
            return back.Ok ? PageResult.Redirect(self) : PageResult.Again(back.Error!);
        }
        if (form.Get("later") is { Length: > 0 } put)
        {
            var one = await c.Run(later, new NeedRef(put, c.Query("case")));
            return one.Ok ? PageResult.Redirect(self, "need.later_hint", action: new HintAction(OverviewView.With(self, "undo", put), "need.undo", Post: true)) : PageResult.Again(one.Error!);
        }
        var host = form.Get("host");
        switch (form.Get("do"))
        {
            case "update":
                var shown = form.Get("shown").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                var run = await c.Run(start, new SystemStart(host, shown, form.Get("restart") == "1", form.Get("containers") == "1"));
                if (run.Ok || run.Error!.Code == "sys.running") return PageResult.Redirect(self);
                // what waits is not what the row stood for: the question, made of what waits now
                return run.Error!.Code == "sys.changed" ? PageResult.Redirect(SystemInstallPage.Address(BoardRules.SystemId(host)) + "?changed=1") : PageResult.Again(run.Error!);
            case "service":
                var service = await c.Run(restart, new UnitRef(host, form.Get("unit")));
                return service.Ok ? PageResult.Redirect(self) : PageResult.Again(service.Error!);
            default:
                return PageResult.Redirect(self);
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title");
        var view = _view!;
        // the list of the machines is JulOS's: there a machine is added, and named, paired or removed (the last icon of its row)
        if (view.Data.Site is { } site && view.Data.Problem is (HostProblem.None or HostProblem.NoHosts))
            page.Add(new ActionBar(null, null, [new LinkButton(site + "/hosts/new", "host.add", ButtonKind.Primary) { IconName = "plus", NewTab = true }]) { Pill = true });
        page.Add(LiveNumbers.Region(HostsTicker.Overview, OverviewView.Address(c: view.Query, "/overview/live"), view.Content(Form.Problem)));
    }
}

/// <summary>The page again, for its region (<see cref="LiveNumbers"/>): the same query, the same checks, the same markup.</summary>
[Part("/overview/live", RechnerPermissions.Read)]
public sealed class OverviewLivePart(ReadOverview read, HostsTicker ticker) : Part
{
    private IComponent[] _content = [];

    public override async ValueTask Load(PageContext c)
    {
        var view = await OverviewView.Load(c, read, ticker);
        if (view is null || LiveNumbers.Keep(c, ticker, HostsTicker.Overview, null, view.Trouble)) { c.Fail(Error.NotFound()); return; }
        _content = view.Content(null);
    }

    public override IComponent Define() => new LivePiece(_content);
}
