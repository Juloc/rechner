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
    public static ConfirmDialog Of(OrderQuestion q, bool shutdown, string address, Error? problem)
    {
        var words = new List<IComponent> { new El(Tag.P, new T(shutdown ? "power.off_q" : "power.restart_q")) };
        if (q.Docker) words.Add(new El(Tag.P, new El(Tag.B, new T(shutdown ? "power.off_julos" : "power.restart_julos"))));
        return new ConfirmDialog(shutdown ? "power.off_title" : "power.restart_title", [.. words], shutdown ? "power.off_go" : "power.restart_go", address, "/", danger: shutdown || q.Docker, icon: "power", problem: problem)
        {
            TitleValues = [("name", q.Name)],
            Fields = [new HiddenField("confirm", "1")],
        };
    }
}

[Page("/machines/{id}/shutdown", RechnerPermissions.Act)]
public sealed class ShutdownPage(ReadOrderQuestion read, ShutDownMachine order) : Page
{
    private OrderQuestion _q = null!;
    private string _id = "";

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        var result = await c.Run(read, new MachineRef(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _q = result.Value;
        if (!_q.Online && Form.Problem is null) c.Redirect("/");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (form.Get("confirm") != "1") return PageResult.Redirect("/machines/" + Uri.EscapeDataString(id) + "/shutdown");
        var done = await c.Run(order, new MachineRef(id));
        return done.Ok ? PageResult.Redirect("/", "power.off_sent") : PageResult.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("power.off_bar");
        page.AddDialog(PowerQuestion.Of(_q, shutdown: true, "/machines/" + Uri.EscapeDataString(_id) + "/shutdown", Form.Problem));
    }
}

[Page("/machines/{id}/restart", RechnerPermissions.Act)]
public sealed class MachineRestartPage(ReadOrderQuestion read, RestartMachine order) : Page
{
    private OrderQuestion _q = null!;
    private string _id = "";

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        var result = await c.Run(read, new MachineRef(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _q = result.Value;
        if (!_q.Online && Form.Problem is null) c.Redirect("/");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (form.Get("confirm") != "1") return PageResult.Redirect("/machines/" + Uri.EscapeDataString(id) + "/restart");
        var done = await c.Run(order, new MachineRef(id));
        return done.Ok ? PageResult.Redirect("/", "power.restart_sent") : PageResult.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("power.restart_bar");
        page.AddDialog(PowerQuestion.Of(_q, shutdown: false, "/machines/" + Uri.EscapeDataString(_id) + "/restart", Form.Problem));
    }
}

/// <summary>The question before a service is restarted: what it does is away for a moment. Only the post of this question's own form orders it (also from the key of a row on the first page).</summary>
[Page("/machines/{id}/service", RechnerPermissions.Act)]
public sealed class ServiceRestartPage(ReadOrderQuestion read, RestartService order, TextCatalog texts) : Page
{
    private OrderQuestion _q = null!;
    private string _id = "", _unit = "", _title = "";

    public static string Address(string hostId, string unit) => "/machines/" + Uri.EscapeDataString(hostId) + "/service?s=" + Uri.EscapeDataString(unit);

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        _unit = c.Query("s") ?? "";
        if (_unit.Length is 0 or > 100) { c.Fail(Error.NotFound()); return; }
        var result = await c.Run(read, new MachineRef(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _q = result.Value;
        _title = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage)).With("power.service_title", ("name", _unit));
        if (!_q.Online && Form.Problem is null) c.Redirect("/");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        var unit = c.Query("s") ?? "";
        if (form.Get("confirm") != "1") return PageResult.Redirect(Address(id, unit));
        var done = await c.Run(order, new UnitRef(id, unit));
        // pressed twice: the first press runs it, the row shows it
        return done.Ok || done.Error!.Code == "sys.running" ? PageResult.Redirect("/") : PageResult.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.TitleOf(_title);
        page.AddDialog(new ConfirmDialog("power.service_title", [new El(Tag.P, new Say("power.service_q", ("host", _q.Name)))], "power.restart_go", Address(_id, _unit), "/", danger: false, icon: "restart", problem: Form.Problem)
        {
            TitleValues = [("name", _unit)],
            Fields = [new HiddenField("confirm", "1")],
        });
    }
}
