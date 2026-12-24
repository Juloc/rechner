using Base.Core;
using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>The question before a machine is restarted. Only the post of this question's own form starts anything; it works without script.</summary>
[Page("/updates/{id}/restart", RechnerPermissions.Update)]
public sealed class RestartPage(ReadRestartQuestion read, StartRestart start, TextCatalog texts) : Page
{
    private RestartQuestion _question = null!;
    private string _id = "", _title = "";
    private string? _from;

    public static string Address(string hostId) => "/updates/" + BoardRules.SystemId(hostId) + "/restart";

    private static string? Host(string? id) => id is not null && id.StartsWith("system:", StringComparison.Ordinal) ? id["system:".Length..] : null;

    public override async ValueTask Load(PageContext c)
    {
        if (Host(c.Route("id")) is not { } host) { c.Fail(Error.NotFound()); return; }
        _id = host;
        _from = c.Query("from");
        var result = await c.Run(read, host);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _question = result.Value;
        _title = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage)).With("sys.restart_title", ("name", _question.Name));
        // nothing to ask any more (it was restarted, or another person was faster): the list says how it stands
        if (!_question.Offered && Form.Problem is null) c.Redirect("/updates");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (Host(c.Route("id")) is not { } host) return PageResult.Fail(Error.NotFound());
        if (form.Get("confirm") != "1") return PageResult.Redirect(Address(host) + PowerQuestion.Keep(c.Query("from")));
        var one = await c.Run(start, host);
        // pressed twice: the first press runs it, the list shows it
        return one.Ok || one.Error!.Code == "sys.running" ? PageResult.Redirect(PowerQuestion.Back(c.Query("from"), host, "/updates")) : UpdatesPage.Answer(one.Error!);
    }

    public override void Define(PageBody page)
    {
        if (!_question.Offered)
        {
            page.Title("upd.title");
            page.Back("/updates");
            if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
            return;
        }
        page.TitleOf(_title);          // on a phone the bar shows it when the question is a page of its own
        page.AddDialog(Dialog(_question, Address(_id) + PowerQuestion.Keep(_from), PowerQuestion.Back(_from, _id, "/updates"), Form.Problem));
    }

    // what the press does: the packages that go in first (all that wait, when a kernel is among them), then how long the machine is away
    private static IComponent[] What(RestartQuestion q)
    {
        var away = new El(Tag.P, new T("sys.restart_q"));
        if (!q.Installs) return [away];
        var n = ("n", q.Packages.ToString(System.Globalization.CultureInfo.InvariantCulture));
        IComponent first = q.Packages == 0 ? new T("sys.restart_all")
            : !q.OnlyKernel ? new Say("sys.restart_n", n)
            : q.Packages == 1 ? new T("sys.restart_one") : new Say("sys.restart_kernel_n", n);
        return [new El(Tag.P, first), away];
    }

    /// <summary>The one question before a restart that the updates page's way carries out; the restart of a machine asks it too.</summary>
    internal static ConfirmDialog Dialog(RestartQuestion q, string address, string back, Error? problem) =>
        new("sys.restart_title", What(q), "sys.restart_go", address, back, danger: false, icon: "power", problem: problem)
        {
            TitleValues = [("name", q.Name)],
            Fields = [new HiddenField("confirm", "1")],
        };
}
