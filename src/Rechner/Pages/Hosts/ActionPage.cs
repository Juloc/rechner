using Base.Ui;

namespace Rechner.Hosts;

/// <summary>
/// The question before an action and its answer (decision 466 of the base: the button is the confirmation): restart or shut down a machine, start, stop or restart one of its services. The page shows what will be done to which machine and one button that names
/// the action; that button is the step's confirmation (<see cref="ConfirmDialog.Confirms"/>, purpose <see cref="RunAction.Purpose"/>), so the person presses once. The post calls <see cref="RunAction"/> and goes back to where the person came from
/// (<c>from</c>, one of the places) with the result as a line: done, or why it could not be done. The machine bar and the lists only lead here; nothing runs by a link (a GET changes nothing). Works without script (PAGE-01).
/// </summary>
[Page("/aktion/{what}", RechnerPermissions.Act, MaxBody = 4096)]
public sealed class ActionPage(ReadActionTarget read, RunAction run) : Page
{
    private static readonly string[] Places = ["/", "/leistung", "/prozesse", "/dienste", "/updates"];

    private ActionTarget _target = null!;
    private string _action = "", _back = "/";

    private static ActionInput Input(PageContext c) => new(c.Route("what"), c.Query("host"), c.Query("unit"));

    /// <summary>The page the person came from (one of the places of the menu, never a value the request says as it stands); the machine stays chosen.</summary>
    private static string Back(PageContext c, ActionInput input)
    {
        var from = c.Query("from");
        if (from is null || !Places.Contains(from)) from = ActionKinds.Parse(input.What) is { } kind && ActionKinds.IsService(kind) ? "/dienste" : "/";
        return from == "/" ? "/" : from + "?host=" + Uri.EscapeDataString(input.Host ?? "");
    }

    public override async ValueTask Load(PageContext c)
    {
        var input = Input(c);
        var result = await c.Run(read, input);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _target = result.Value;
        _back = Back(c, input);
        var from = c.Query("from");
        _action = "/aktion/" + input.What + "?host=" + Uri.EscapeDataString(input.Host!) + (input.Unit is { Length: > 0 } ? "&unit=" + Uri.EscapeDataString(input.Unit) : "") + (from is not null && Places.Contains(from) ? "&from=" + Uri.EscapeDataString(from) : "");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var input = Input(c);
        var result = await c.Run(run, input);
        if (!result.Ok) return PageResult.From(result.Error!);
        var outcome = result.Value;
        return PageResult.Redirect(Back(c, input), outcome.Ok ? "act.done." + ActionKinds.Word(ActionKinds.Parse(input.What)!.Value) : "act.failed." + outcome.Word);
    }

    private static string IconOf(ActionKind kind) => kind switch { ActionKind.Reboot or ActionKind.Restart => "refresh", ActionKind.Poweroff => "power", ActionKind.Start => "play", _ => "pause" };

    public override void Define(PageBody page)
    {
        var kind = _target.Kind;
        var word = ActionKinds.Word(kind);
        page.Title("act." + word + ".title");
        if (_target.Host is not { } host || _target.Problem != HostProblem.None)
        {
            page.AddDialog(new DialogCard("act." + word + ".title", _back, [_target.Host is null ? ProblemView.For(_target.Problem, false) : ProblemView.For(_target.Problem, true)], [], [new LinkButton(_back, "soon.back", ButtonKind.Primary) { IconName = Ic.Left }]));
            return;
        }
        var question = ActionKinds.IsService(kind) ? new Say("act." + word + ".q", ("host", host.Name), ("unit", _target.Unit)) : new Say("act." + word + ".q", ("host", host.Name));
        page.AddDialog(new ConfirmDialog("act." + word + ".title", [new Muted(question)], "act." + word + ".do", _action, _back, danger: kind != ActionKind.Start, icon: IconOf(kind)) { Confirms = RunAction.Purpose });
    }
}
