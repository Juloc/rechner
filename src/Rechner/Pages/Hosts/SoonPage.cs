using Base.Service;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>
/// Where every action of V1 leads: Rechner only looks in this version (the owner, 8 December: "first look, actions after"), so the buttons, icons and menus are drawn but nothing runs. The page says that the action comes with V1.1 and leads back. A form that
/// is sent to it (the chosen rows of a table) only comes back here as a visit: nothing of what was chosen is used or kept.
/// </summary>
[Page("/soon/{what}", RechnerPermissions.Read, MaxBody = 8192)]
public sealed class SoonPage : Page
{
    private static readonly HashSet<string> Known = ["end", "force", "priority", "copy", "stop", "start", "restart-service", "logs", "install", "install-one", "check", "restart", "shutdown"];

    private string _what = "other";

    public override ValueTask Load(PageContext c)
    {
        var what = c.Route("what") ?? "";
        _what = Known.Contains(what) ? what : "other";
        return ValueTask.CompletedTask;
    }

    public override ValueTask<PageResult> Post(PageContext c, FormData form) => ValueTask.FromResult(PageResult.Redirect("/soon/" + _what));

    public override void Define(PageBody page) =>
        page.Title("soon.title").AddDialog(new DialogCard("soon.title", "/", [new El(Tag.P, new T("soon.text")), new El(Tag.P, new T("soon.what_" + _what)).Class("muted")], [], [new LinkButton("/", "soon.back", ButtonKind.Primary) { IconName = Ic.Left }]));
}
