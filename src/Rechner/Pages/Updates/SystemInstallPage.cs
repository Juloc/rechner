using System.Globalization;
using Base.Core;
using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// The question before all system packages of a machine are installed: how many, how many of them close a security hole, that all go together, whether the machine needs a restart afterwards, and, with docker or containerd among them,
/// that what runs on the machine is away for a moment. Only the post of this question's own form starts anything; it works without script.
/// </summary>
[Page("/updates/{id}/install", RechnerPermissions.Update)]
public sealed class SystemInstallPage(ReadUpdate read, StartSystemUpdate start) : Page
{
    private UpdateDetail _detail = null!;
    private string _id = "";

    public static string Address(string id) => "/updates/" + id + "/install";

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        if (!_id.StartsWith("system:", StringComparison.Ordinal)) { c.Fail(Error.NotFound()); return; }
        var result = await c.Run(read, new UpdateDetailQuery(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _detail = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (!id.StartsWith("system:", StringComparison.Ordinal)) return PageResult.Fail(Error.NotFound());
        // a post that is not this question's own form starts nothing: it leads to the question
        if (form.Get("confirm") != "1") return PageResult.Redirect(Address(id));
        var one = await c.Run(start, id["system:".Length..]);
        return one.Ok ? PageResult.Redirect("/updates/" + id) : UpdatesPage.Answer(one.Error!);
    }

    public override void Define(PageBody page)
    {
        var row = _detail.Row;
        var host = _detail.Host;
        if (row is null || host is null || !BoardRules.CanTry(row))
        {
            page.Back("/updates");
            page.Title("upd.system");
            if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
            else if (row is null) page.Add(_detail.Problem != HostProblem.None ? ProblemView.For(_detail.Problem, false) : BoardView.SourceNotice(_detail.Source));
            else page.Add(Notice.Info(new Say("err.sys." + (row.State == UpdateStates.Running ? "running" : (host is null ? null : SystemRunRules.Why(host)) ?? "nothing"))));
            return;
        }
        var all = _detail.Counts!;
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        var question = new List<IComponent>
        {
            new Muted(new Say(all.All == 1 ? "sys.q_count_one" : "sys.q_count", ("n", N(all.All)), ("name", host.Name))),
            new Muted(new Say(all.Security == 0 ? "sys.q_security_none" : all.Security == 1 ? "sys.q_security_one" : "sys.q_security", ("n", N(all.Security)))),
            new Muted("sys.q_together"),
            new Muted(_detail.RebootExpected ? "sys.q_reboot" : "sys.q_noreboot"),
        };
        if (SystemRunRules.TouchesContainers(host.Packages)) question.Add(new Muted("sys.q_containers"));
        page.Title("sys.confirm_title").AddDialog(new ConfirmDialog("sys.confirm_title", [.. question], "sys.confirm_go", Address(_id), "/updates/" + _id, danger: false, icon: "upload", problem: Form.Problem)
        {
            Fields = [new HiddenField("confirm", "1")],
        });
    }
}
