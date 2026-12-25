using Base.Core;
using Base.Ui;
using Rechner.Updates;

namespace Rechner.Hosts;

/// <summary>
/// The question before a machine is shut down or restarted. Only the post of this question's own form orders anything; it works without script. A machine that runs Docker may be the one JulOS runs on, and nothing tells which
/// that is, so its question also says that JulOS is gone then.
/// </summary>
internal static class PowerQuestion
{
    /// <summary>
    /// The page a question was opened on, to go back to: a word of a fixed list, never an address of the request. Anything else is <paramref name="otherwise"/>.
    /// </summary>
    public static string Back(string? from, string hostId, string otherwise = "/") => from switch
    {
        "overview" => "/",
        "updates" => "/updates",
        "performance" or "processes" or "services" => "/" + from + "?host=" + Uri.EscapeDataString(hostId),
        _ => otherwise,
    };

    /// <summary>The same word again for the post's address; nothing for an unknown one.</summary>
    public static string Keep(string? from, char sign = '?') => from is "overview" or "updates" or "performance" or "processes" or "services" ? sign + "from=" + from : "";

    /// <summary>In place of the question: why this machine is not shut down from here.</summary>
    public static DialogCard No(OrderQuestion q, string back)
    {
        var words = new List<IComponent> { new El(Tag.P, new T("err.sys." + ShutdownRules.Code(q.Lock))) };
        if (q.Carrier is { } under) words.Add(new El(Tag.P, new Say("power.runs_on", ("name", under))));
        return new(NoTitle(q.Lock), back, [.. words], [], [new LinkButton(back, "common.close", ButtonKind.Primary) { IconName = Ic.Check }]) { TitleValues = [("name", q.Name)] };
    }

    public static string NoTitle(ShutdownLock why) => why == ShutdownLock.Container ? "power.no_container_title" : "power.no_off_title";

    public static ConfirmDialog Of(OrderQuestion q, bool shutdown, string address, string back, Error? problem)
    {
        var words = new List<IComponent> { new El(Tag.P, new T(shutdown ? "power.off_q" : "power.restart_q")) };
        // a machine with guests or Docker has no shutdown (No): these two are of the restart
        if (q.Guests && !shutdown) words.Add(new El(Tag.P, new El(Tag.B, new T("power.restart_guests"))));
        if (q.KernelStays && !shutdown) words.Add(new El(Tag.P, new T("power.kernel_stays")));
        if (q.Docker && !shutdown) words.Add(new El(Tag.P, new El(Tag.B, new T("power.restart_julos"))));
        return new ConfirmDialog(shutdown ? "power.off_title" : "power.restart_title", [.. words], shutdown ? "power.off_go" : "power.restart_go", address, back, danger: shutdown || q.Docker || q.Guests, icon: "power", problem: problem)
        {
            TitleValues = [("name", q.Name)],
            Fields = [new HiddenField("confirm", "1")],
        };
    }
}

[Page("/machines/{id}/shutdown", RechnerPermissions.Act)]
public sealed class ShutdownPage(ReadOrderQuestion read, ShutDownMachine order, TextCatalog texts) : Page
{
    private OrderQuestion _q = null!;
    private string _id = "", _title = "";
    private string? _from;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        var result = await c.Run(read, new QuestionOf(_id, Shutdown: true));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _q = result.Value;
        // on a phone the bar shows it: the name of the machine is in it
        _title = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage)).With(_q.Lock == ShutdownLock.None ? "power.off_title" : PowerQuestion.NoTitle(_q.Lock), ("name", _q.Name));
        _from = c.Query("from");
        if (!_q.Online && Form.Problem is null) c.Redirect(PowerQuestion.Back(_from, _id));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (form.Get("confirm") != "1") return PageResult.Redirect("/machines/" + Uri.EscapeDataString(id) + "/shutdown" + PowerQuestion.Keep(c.Query("from")));
        var done = await c.Run(order, new MachineRef(id));
        return done.Ok ? PageResult.Redirect(PowerQuestion.Back(c.Query("from"), id), "power.off_sent") : PageResult.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.TitleOf(_title);
        if (_q.Lock != ShutdownLock.None) { page.AddDialog(PowerQuestion.No(_q, PowerQuestion.Back(_from, _id))); return; }
        page.AddDialog(PowerQuestion.Of(_q, shutdown: true, "/machines/" + Uri.EscapeDataString(_id) + "/shutdown" + PowerQuestion.Keep(_from), PowerQuestion.Back(_from, _id), Form.Problem));
    }
}

[Page("/machines/{id}/restart", RechnerPermissions.Act)]
public sealed class MachineRestartPage(ReadOrderQuestion read, ReadRestartQuestion waiting, RestartMachine order, TextCatalog texts) : Page
{
    private OrderQuestion _q = null!;
    private RestartQuestion? _kernel;
    private string _id = "", _title = "";
    private string? _from;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        var result = await c.Run(read, new QuestionOf(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _q = result.Value;
        // on a phone the bar shows it: the name of the machine is in it
        _title = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage)).With(_q.Lock == ShutdownLock.Container ? PowerQuestion.NoTitle(_q.Lock) : "power.restart_title", ("name", _q.Name));
        _from = c.Query("from");
        _kernel = await Offered(c, _id);
        if (!_q.Online && Form.Problem is null) c.Redirect(PowerQuestion.Back(_from, _id));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (form.Get("confirm") != "1") return PageResult.Redirect("/machines/" + Uri.EscapeDataString(id) + "/restart" + PowerQuestion.Keep(c.Query("from")));
        var handed = await Offered(c, id) is not null;
        var done = await c.Run(order, new MachineRef(id));
        var back = PowerQuestion.Back(c.Query("from"), id);
        // the handed over restart says itself in its row how it goes; pressed twice, the first press runs it
        if (handed && (done.Ok || done.Error!.Code == "sys.running")) return PageResult.Redirect(back);
        return done.Ok ? PageResult.Redirect(back, "power.restart_sent") : PageResult.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.TitleOf(_title);
        if (_q.Lock == ShutdownLock.Container) { page.AddDialog(PowerQuestion.No(_q, PowerQuestion.Back(_from, _id))); return; }
        var address = "/machines/" + Uri.EscapeDataString(_id) + "/restart" + PowerQuestion.Keep(_from);
        if (_kernel is not null) page.AddDialog(RestartPage.Dialog(_kernel, address, PowerQuestion.Back(_from, _id), Form.Problem));
        else page.AddDialog(PowerQuestion.Of(_q, shutdown: false, address, PowerQuestion.Back(_from, _id), Form.Problem));
    }

    // the question of the updates page's restart, when that one is offered to this person
    private async ValueTask<RestartQuestion?> Offered(PageContext c, string id) =>
        c.Allows(RechnerPermissions.Update) && await c.Run(waiting, id) is { Ok: true } found && found.Value.Offered ? found.Value : null;
}

/// <summary>The question before a service is restarted: what it does is away for a moment. Only the post of this question's own form orders it (also from the key of a row on the first page).</summary>
[Page("/machines/{id}/service", RechnerPermissions.Act)]
public sealed class ServiceRestartPage(ReadOrderQuestion read, RestartService order, TextCatalog texts) : Page
{
    private OrderQuestion _q = null!;
    private string _id = "", _unit = "", _title = "";

    public static string Address(string hostId, string unit, string? from = null) => "/machines/" + Uri.EscapeDataString(hostId) + "/service?s=" + Uri.EscapeDataString(unit) + PowerQuestion.Keep(from, '&');
    private string? _from;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        _unit = c.Query("s") ?? "";
        if (_unit.Length is 0 or > 100) { c.Fail(Error.NotFound()); return; }
        var result = await c.Run(read, new QuestionOf(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _q = result.Value;
        _title = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage)).With("power.service_title", ("name", _unit));
        _from = c.Query("from");
        if (!_q.Online && Form.Problem is null) c.Redirect(PowerQuestion.Back(_from, _id));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        var unit = c.Query("s") ?? "";
        if (form.Get("confirm") != "1") return PageResult.Redirect(Address(id, unit, c.Query("from")));
        var done = await c.Run(order, new UnitRef(id, unit));
        // pressed twice: the first press runs it, the row shows it
        var back = PowerQuestion.Back(c.Query("from"), id);
        if (done.Ok) return PageResult.Redirect(back, "power.service_sent");
        return done.Error!.Code == "sys.running" ? PageResult.Redirect(back) : PageResult.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.TitleOf(_title);
        page.AddDialog(new ConfirmDialog("power.service_title", [new El(Tag.P, new Say("power.service_q", ("host", _q.Name)))], "power.restart_go", Address(_id, _unit, _from), PowerQuestion.Back(_from, _id), danger: false, icon: "restart", problem: Form.Problem)
        {
            TitleValues = [("name", _unit)],
            Fields = [new HiddenField("confirm", "1")],
        });
    }
}
