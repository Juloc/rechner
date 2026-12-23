using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Hosts;

/// <summary>The side panel of one process, written the same way by the page (an address with <c>?panel=</c>, no script) and by the part the table fetches (script): ONE function (decision 421).</summary>
public static class ProcessPanel
{
    private static void Value(ref Html h, string text) => h.Text(text);

    public static SidePanel Build(HostSummary host, ProcessInfo p, string? parent, string closeHref)
    {
        var alive = p.State != ProcState.Zombie;
        IComponent head = new El(Tag.Div, new Markup((ref Html h) => { Tags.Process(ref h, p.State); h.Open(Tag.Span); h.Class("rm"u8); h.T("panel.where", ("pid", p.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("host", host.Name)); h.Close(Tag.Span); })).Class("pan-head");
        IComponent chart = new El(Tag.Div,
            new El(Tag.H3, new T("panel.cpu")),
            new Markup((ref Html h) => new Spark(p.CpuSeries) { LabelKey = "panel.cpu", Min = 0 }.Write(ref h))).Class("pan-sec");
        IComponent facts = new El(Tag.Div, new El(Tag.H3, new T("panel.details")), new Facts(
            ("panel.cpu_now", new Markup((ref Html h) => h.Text(Fmt.Percent(ref h, p.Cpu)))),
            ("panel.memory", new Markup((ref Html h) => h.Text(Fmt.Mb(ref h, p.RamMb)))),
            ("panel.threads", new Text(p.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            ("panel.files", new Text(p.OpenFiles.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            ("panel.disk", new Markup((ref Html h) => h.T("panel.rw", ("r", Fmt.Mb(ref h, p.DiskReadMb)), ("w", Fmt.Mb(ref h, p.DiskWriteMb))))),
            ("panel.user", new Text(p.User)),
            ("panel.nice", new Markup((ref Html h) => h.T("panel.normal", "n", p.Nice.ToString(System.Globalization.CultureInfo.InvariantCulture)))),
            ("panel.started", new Markup((ref Html h) => Fmt.Uptime(ref h, p.UptimeMinutes))),
            ("panel.parent", new Text(parent ?? "–")),
            ("panel.command", new Text(p.Command)))).Class("pan-sec");
        IComponent foot = alive
            ? new El(Tag.Div,
                new LinkButton("/soon/priority", "act.priority", ButtonKind.Quiet) { IconName = "sliders" },
                new LinkButton("/soon/force", "act.force", ButtonKind.Quiet) { IconName = "x-circle" },
                new LinkButton("/soon/end", "act.end", ButtonKind.Primary) { IconName = "power" }).Class("pan-acts")
            : new El(Tag.P, new T("panel.zombie")).Class("muted");
        return new SidePanel(closeHref, head, chart, facts) { Title = p.Name, Foot = foot };
    }
}

/// <summary>The panel of a process for the table of the processes page: fetched by the table's script by the process's GUID, and the same part for a person who opens its address.</summary>
[Part("/processes/{id:guid}/panel", RechnerPermissions.Read)]
public sealed class ProcessPanelPart(ReadProcess read) : Part
{
    private ProcessDetail? _detail;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _detail = result.Value;
    }

    public override IComponent Define() => ProcessPanel.Build(_detail!.Host, _detail.Process, _detail.Parent, "/processes?host=" + _detail.Host.Id);
}
