using System.Globalization;
using Base.Core;
using Base.Ui;
using Rechner.Updates;

namespace Rechner.Hosts;

/// <summary>What stands on the first page, made once and written by the page and by its live part.</summary>
internal sealed class OverviewView(OverviewData data, OverviewQueryString query, bool update, bool act, TimeZoneInfo zone)
{
    public OverviewData Data => data;
    public OverviewQueryString Query => query;

    public static async Task<OverviewView?> Load(PageContext c, ReadOverview read, HostsTicker ticker)
    {
        if (c.Caller is { } me) ticker.Watch(me.UserId, HostsTicker.Overview);
        var query = OverviewQueryString.Of(c);
        var result = await c.Run(read, new OverviewQuery(query.Case));
        if (!result.Ok) { c.Fail(result.Error!); return null; }
        if (result.Value.Busy) ticker.Jobs(c.Caller!.UserId);
        var zone = c.Request.HttpContext.RequestServices.GetService(typeof(Base.Service.Zones)) is Base.Service.Zones zones ? zones.For(c.Caller) : TimeZoneInfo.Utc;
        return new(result.Value, query, c.Allows(RechnerPermissions.Update), c.Allows(RechnerPermissions.Act), zone);
    }

    public static string Address(PageContext c, string path) => Address(OverviewQueryString.Of(c), path);

    public static string Address(OverviewQueryString c, string path)
    {
        var parts = new List<string>();
        if (c.Case is { } name) parts.Add("case=" + Uri.EscapeDataString(name));
        if (c.All) parts.Add("all=1");
        return parts.Count == 0 ? path : path + "?" + string.Join('&', parts);
    }

    public static string With(string address, string name, string value) => address + (address.Contains('?') ? "&" : "?") + name + "=" + Uri.EscapeDataString(value);

    public HostProblem Trouble => data.Problem != HostProblem.None ? data.Problem : data.Hosts.Select(h => h.Problem).FirstOrDefault(LiveNumbers.Momentary);

    public IComponent[] Content(Error? problem)
    {
        if (data.Problem != HostProblem.None) return [ProblemView.For(data.Problem, false)];
        var self = Address(query, "/");
        return
        [
            new SwapPart("stand", new StandLine(data, problem)),
            new SwapPart("liste", new NeedsPart(data, self, query with { All = !query.All }, query.All, update, act)),
            new NumbersStrip(data, zone),
            new El(Tag.H2, new T("overview.machines")).Class("ov-title"),
            MachineTable.Of(data, update, act),
        ];
    }
}

internal sealed record OverviewQueryString(string? Case, bool All)
{
    public static OverviewQueryString Of(PageContext c) => new(c.Query("case") is { Length: > 0 and <= 10 } name ? name : null, c.Query("all") == "1");
}

/// <summary>The state of everything in one line.</summary>
internal sealed class StandLine(OverviewData data, Error? problem) : IComponent
{
    public void Write(ref Html h)
    {
        if (problem is not null) Notice.Danger(new ProblemText(problem)).Write(ref h);
        var (now, soon) = (data.Needs.Count(NeedLevel.Now), data.Needs.Count(NeedLevel.Soon));
        var all = data.Hosts.Count(x => x.Counted);
        var on = data.Hosts.Count(x => x.Online && x.Counted);
        var detail = on == all ? h.Plain("stand.all_on").Replace("{n}", N(all), StringComparison.Ordinal)
            : h.Plain("stand.some_on").Replace("{n}", N(on), StringComparison.Ordinal).Replace("{all}", N(all), StringComparison.Ordinal);
        if (data.Needs.Later > 0) detail += " · " + h.Plain("stand.later").Replace("{n}", N(data.Needs.Later), StringComparison.Ordinal);
        var (kind, say) = now > 0 ? (NoticeKind.Danger, now == 1 ? h.Plain("stand.now_one") : h.Plain("stand.now").Replace("{n}", N(now), StringComparison.Ordinal))
            : soon > 0 ? (NoticeKind.Warn, h.Plain("stand.soon").Replace("{n}", N(soon), StringComparison.Ordinal))
            : (NoticeKind.Ok, h.Plain("stand.ok"));
        Notice.State(kind, new Text(say), new Text(detail)).Write(ref h);
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The two columns: the needs with their words in the person's language and their keys.</summary>
internal sealed class NeedsPart(OverviewData data, string self, OverviewQueryString more, bool all, bool update, bool act) : IComponent
{
    public void Write(ref Html h)
    {
        var list = new List<Need>(data.Needs.Needs.Count);
        foreach (var n in data.Needs.Needs) list.Add(Row(ref h, n));
        new NeedsList(list) { Lanes = true, All = all, MoreHref = OverviewView.Address(more, "/") }.Write(ref h);
    }

    private Need Row(ref Html h, HostNeed n)
    {
        var host = data.Machines.First(m => m.Host.Id == n.HostId);
        var (icon, title, line) = Words(ref h, n, host);
        var row = new Need(n.Id, icon, title, line)
        {
            Step = n.Level switch { NeedLevel.Now => NeedStep.Now, NeedLevel.Soon => NeedStep.Soon, _ => NeedStep.Note },
            Done = n.Done,
        };
        if (n.Level == NeedLevel.Note) return row;
        // a job takes the place of "later"; while it runs there is nothing to put off
        var second = n.Job is JobPhase.None or JobPhase.Failed
            ? new Form(self, [new HiddenField("later", n.Id), Button.Outline("need.later", Ic.Clock)]) { SwapParts = ["stand", "liste"], Layout = "" }
            : null;
        return row with { First = Key(n, host), Second = second };
    }

    private IComponent Key(HostNeed n, MachineFacts m)
    {
        var strong = n.Level == NeedLevel.Now;
        var kind = strong ? ButtonKind.Primary : ButtonKind.Outline;
        var id = Uri.EscapeDataString(n.HostId);
        IComponent Look(string to) => new LinkButton(to, "need.look", kind) { IconName = Ic.Eye };
        JobKeyState state = n.Job switch
        {
            JobPhase.Running => JobKeyState.Running(n.Kind == NeedKind.Service ? null : n.Percent),
            JobPhase.Done => JobKeyState.Done(),
            JobPhase.Failed => JobKeyState.Failed("need.failed"),
            _ => JobKeyState.Ready,
        };
        switch (n.Kind)
        {
            case NeedKind.Security:
                if (!update || m.Order is not { } order || !order.Allowed && n.Job == JobPhase.None) return Look(SystemInstallPage.Address(BoardRules.SystemId(n.HostId)));
                return new JobKey(self, "need.update")
                {
                    Id = "k-" + n.Id, Kind = kind, IconName = Ic.Refresh, State = state, Parts = ["stand", "liste"],
                    Fields = [("do", "update"), ("host", n.HostId), ("shown", order.Shown), ("restart", order.Restart ? "1" : "0"), ("containers", order.Containers ? "1" : "0")],
                    // docker or containerd go in: what runs in containers is away for a moment, so it asks first
                    Question = order.Containers ? SystemInstallPage.Address(BoardRules.SystemId(n.HostId)) : null,
                };
            case NeedKind.Restart:
                // the restart of the machine asks the one question and hands over where a kernel goes in; a host of other machines has only that one
                var ask = act ? "/machines/" + id + "/restart" : update && !m.Host.Proxmox ? RestartPage.Address(n.HostId) : null;
                if (ask is null) return Look("/updates");
                return new JobKey(ask, "need.restart") { Id = "k-" + n.Id, Kind = kind, IconName = "power", State = state, Parts = ["stand", "liste"], Question = ask };
            // many at once: the services page shows them
            case NeedKind.Service when n.Subject.Length == 0: return Look("/services?host=" + id + "&f=failed");
            case NeedKind.Service:
                if (!act) return Look("/services?host=" + id);
                // asks first, like every order to a machine; the key follows the job
                var question = ServiceRestartPage.Address(n.HostId, n.Subject);
                return new JobKey(question, "need.restart") { Id = "k-" + n.Id, Kind = kind, IconName = "restart", State = state, Parts = ["stand", "liste"], Question = question };
            case NeedKind.Cpu: return Look("/processes?host=" + id);
            case NeedKind.Heat: return Look("/performance?host=" + id + "&tile=temp");
            case NeedKind.Memory: return Look("/performance?host=" + id + "&tile=mem");
            case NeedKind.Disk: return new LinkButton(DiskPage.Address(n.HostId, n.Subject), "need.look", kind) { IconName = Ic.Eye, Dialog = true };
            default: return Look("/performance?host=" + id);
        }
    }

    private static (string Icon, string Title, string? Line) Words(ref Html h, HostNeed n, MachineFacts m)
    {
        string T(ref Html h, string key, params (string Name, string Value)[] values)
        {
            var text = h.Plain(key);
            foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
            return text;
        }
        var count = n.Number.ToString(CultureInfo.InvariantCulture);
        string On(string line) => n.Host + " · " + line;
        switch (n.Kind)
        {
            case NeedKind.Disk:
                var percent = Fmt.Percent(ref h, n.Value);
                var room = n.Days is { } days
                    ? T(ref h, Whole(days) == 1 ? "need.disk.day" : "need.disk.days", ("n", Whole(days).ToString(CultureInfo.InvariantCulture)))
                    : T(ref h, "need.disk.free", ("gb", Fmt.Gb(ref h, n.FreeGb)));
                return ("disk", T(ref h, "need.disk." + DiskRules.Word(n.Subject), ("name", DiskRules.Name(n.Subject))), On(percent + " " + h.Plain("need.disk.used") + ", " + room));
            case NeedKind.Security:
                return ("shield", n.Number == 1 ? h.Plain("need.security.one") : T(ref h, "need.security.title", ("n", count)),
                    On(T(ref h, "need.security.line", ("n", n.Total.ToString(CultureInfo.InvariantCulture)))));
            case NeedKind.Gone: return ("plug", T(ref h, "need.gone.title", ("host", n.Host)), On(Since(ref h, n.Number)));
            case NeedKind.Heat: return ("thermometer", T(ref h, "need.heat.title", ("host", n.Host)), On(count + " °C"));
            case NeedKind.Service when n.Subject.Length == 0: return ("bolt", T(ref h, "need.services.title", ("n", count)), On(n.Note ?? ""));
            case NeedKind.Service:
                var what = n.Note is null ? h.Plain("need.service.line") : n.Note.StartsWith("svc.desc.", StringComparison.Ordinal) ? h.Plain(n.Note) : n.Note;
                return ("bolt", T(ref h, "need.service.title", ("name", n.Subject)), On(what));
            case NeedKind.Restart when n.Value > 0: return ("power", h.Plain("need.kernel.title"), On(h.Plain("need.kernel.line")));
            case NeedKind.Restart: return ("power", h.Plain("need.restart.title"), On(h.Plain(n.Number == 1 ? "need.restart.kernel" : "need.restart.line")));
            case NeedKind.Cpu:
            case NeedKind.Memory:
                return (n.Kind == NeedKind.Cpu ? "flame" : "memory",
                    T(ref h, n.Kind == NeedKind.Cpu ? "need.cpu.title" : "need.memory.title", ("n", n.Total.ToString(CultureInfo.InvariantCulture)), ("m", count)),
                    On(n.Note is { Length: > 0 } top ? T(ref h, "need.cpu.line", ("name", top)) : h.Plain("need.load.line")));
            default:
                return ("power", T(ref h, "need.off.title", ("host", n.Host)), n.Number < 0 ? null : Since(ref h, n.Number));
        }
    }

    // full days left; a hair under a whole one is that one, and never "0 days"
    private static int Whole(double days) => Math.Max(1, (int)Math.Floor(days + 0.05));

    // "for 12 min", "for 3 h", "for 2 days"
    private static string Since(ref Html h, int minutes)
    {
        var (key, n) = minutes >= 2880 ? ("need.since_days", minutes / 1440) : minutes >= 60 ? ("need.since_hours", minutes / 60) : ("need.since_min", minutes);
        return h.Plain(key).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}

/// <summary>The four numbers, each with the last hour (the disks: the last months) as small columns.</summary>
internal sealed class NumbersStrip(OverviewData data, TimeZoneInfo zone) : IComponent
{
    public void Write(ref Html h)
    {
        var on = data.Machines.Where(m => m.Host.Online && m.Host.Counted).Select(m => m.Host).ToList();
        var numbers = data.Numbers;
        var cpu = on.Count > 0 ? on.Average(x => x.Cpu) : 0;
        var ramAll = on.Sum(x => x.MemTotalGb);
        var ramUsed = on.Sum(x => x.MemUsedGb);
        var disks = on.SelectMany(x => x.Disks).ToList();
        var diskAll = disks.Sum(x => x.TotalGb);
        var diskUsed = disks.Sum(x => x.UsedGb);
        double netIn = on.Sum(x => x.NetIn), netOut = on.Sum(x => x.NetOut);

        var top = on.MaxBy(x => x.Cpu);
        var cpuSub = top is null ? null : h.Plain("number.highest").Replace("{host}", top.Name, StringComparison.Ordinal).Replace("{n}", Fmt.Number(ref h, top.Cpu, 0), StringComparison.Ordinal);
        var ramSub = Of(ref h, ramUsed, ramAll);
        var diskSub = Of(ref h, diskUsed, diskAll);
        var netSub = "↓ " + Fmt.Number(ref h, netIn, 1) + "  ↑ " + Fmt.Number(ref h, netOut, 1);
        new NumberStrip("overview.numbers",
            Box(ref h, "cpu", Fmt.Percent(ref h, cpu), "number.cpu", numbers.Cpu, " %", 0, cpuSub, false),
            Box(ref h, "memory", Fmt.Percent(ref h, ramAll > 0 ? 100 * ramUsed / ramAll : 0), "number.ram", numbers.Ram, " %", 5, ramSub, false),
            Box(ref h, "disk", Fmt.Percent(ref h, diskAll > 0 ? 100 * diskUsed / diskAll : 0), "number.disk", numbers.Disk, " %", 2, diskSub, true),
            Box(ref h, "network", Fmt.Mbs(ref h, netIn + netOut), "number.net", numbers.Net, " MB/s", 7, netSub, false)).Write(ref h);
    }

    private static string Of(ref Html h, double used, double all)
    {
        var (unit, by) = all >= 1000 ? ("TB", 1000.0) : ("GB", 1.0);
        var decimals = by > 1 ? 1 : 0;
        return h.Plain("number.of").Replace("{used}", Fmt.Number(ref h, used / by, decimals), StringComparison.Ordinal).Replace("{all}", Fmt.Number(ref h, all / by, decimals) + " " + unit, StringComparison.Ordinal);
    }

    private NumberBox Box(ref Html h, string icon, string text, string key, IReadOnlyList<NumberCurve> curve, string unit, int cat, string? sub, bool months)
    {
        var moments = new List<SparkMoment>(curve.Count);
        var values = new double[curve.Count];
        for (var i = 0; i < curve.Count; i++)
        {
            values[i] = curve[i].Value;
            var at = months ? h.Plain("month." + curve[i].At.Month.ToString(CultureInfo.InvariantCulture))
                : TimeZoneInfo.ConvertTime(curve[i].At, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
            moments.Add(new(at, Fmt.Number(ref h, curve[i].Value, 1) + unit));
        }
        // a share stands as high as it is (0 to 100 %); a rate has no top of its own, there the highest value is the top
        return new NumberBox(icon, text, key, "/performance") { ShowIcon = true, Cat = cat, Spark = values, SparkForm = PartForm.B, SparkMax = unit == " %" ? 100 : null, SparkMoments = moments, Sub = sub };
    }
}

/// <summary>The machines: memory and disk say their size and have their bar beside it; four icons lead to what can be done with a machine.</summary>
internal static class MachineTable
{
    private static string Sizes(ref Html h, double used, double all) => all >= 1000
        ? Fmt.Number(ref h, used / 1000, 1) + " / " + Fmt.Number(ref h, all / 1000, 0) + " TB"
        : Fmt.Number(ref h, used, all < 100 ? 1 : 0) + " / " + Fmt.Number(ref h, all, 0) + " GB";

    public static IComponent Of(OverviewData data, bool update, bool act)
    {
        var site = data.Site;
        var security = data.Machines.ToDictionary(m => m.Host.Id, m => (m.Packages, m.Security), StringComparer.Ordinal);
        Column<HostSummary>[] columns =
        [
            new("host.col.name", static (ref Html h, HostSummary x) =>
            {
                h.Text(x.Name);
                if (!x.Container) return;
                h.Text(" ");
                h.Open(Tag.Span); h.Class("muted"u8);
                if (x.Carrier is { } under) h.T("host.runs_on", "name", under); else h.T("host.in_container");
                h.Close(Tag.Span);
            }) { Link = static (ref Html h, HostSummary x) => h.Set(Attr.Href, "/performance?host=" + x.Id), Width = ColumnWidth.Narrow },
            new("host.col.state", static (ref Html h, HostSummary x) =>
            {
                if (x.Problem == HostProblem.NoAgent) Badge.Write(ref h, "problem.noagent_short", "no", "plug", true);
                else if (!x.Online) Badge.Write(ref h, "host.off", "no", "power", true);
                else if (x.State == HostState.Warn) Badge.Write(ref h, "host.warn", "gone", "alert", true);
                else Badge.Write(ref h, "host.online", "ok", "check-circle", true);
            }) { State = true },
            new("host.col.system", static (ref Html h, HostSummary x) => h.Text(x.Os)) { From = ColumnFrom.Xl, PhoneHide = true },
            new("host.col.cpu_spark", static (ref Html h, HostSummary x) => { if (x.Online) new Spark(x.CpuSeries) { LabelKey = "perf.last_minute", Form = PartForm.A, Tone = x.Cpu >= NeedsRules.LoadPercent ? "warn" : "" }.Write(ref h); else h.Text("–"); }) { From = ColumnFrom.L, PhoneHide = true, Width = ColumnWidth.Narrow },
            new("host.col.now", static (ref Html h, HostSummary x) => h.Text(x.Online ? Fmt.Percent(ref h, x.Cpu) : "–")) { End = true },
            new("host.col.ram_now", static (ref Html h, HostSummary x) =>
            {
                if (x.Online) new Meter(x.MemPercent, 100) { Inline = true, Text = Sizes(ref h, x.MemUsedGb, x.MemTotalGb), LabelKey = "host.col.ram_now", WarnAt = 80, DangerAt = 90 }.Write(ref h);
                else h.Text("–");
            }) { From = ColumnFrom.M, Width = ColumnWidth.Medium },
            new("host.col.disk", static (ref Html h, HostSummary x) =>
            {
                if (x.Online) new Meter(x.DiskPercent, 100) { Inline = true, Text = Sizes(ref h, x.DiskTotalGb - x.DiskFreeGb, x.DiskTotalGb), LabelKey = "host.col.disk", WarnAt = 80, DangerAt = 90 }.Write(ref h);
                else h.Text("–");
            }) { From = ColumnFrom.M, PhoneHide = true, Width = ColumnWidth.Medium },
            new("host.col.up", static (ref Html h, HostSummary x) => { if (x.Online) h.T("uptime.since", "n", x.UptimeDays.ToString(CultureInfo.InvariantCulture)); else h.Text("–"); }) { From = ColumnFrom.Xl, PhoneHide = true },
            new("host.col.updates", (ref Html h, HostSummary x) =>
            {
                h.Open(Tag.Span); h.Class("ov-upd"u8);
                var (packages, secure) = security.GetValueOrDefault(x.Id);
                if (!x.Online) h.Text("?"); else h.Text(packages.ToString(CultureInfo.InvariantCulture));
                if (x.Online && secure > 0)
                {
                    h.Open(Tag.Span); h.Class("ov-sec"u8); h.AttrT(Attr.Title, "host.security_of", ("n", secure.ToString(CultureInfo.InvariantCulture)));
                    Icon.WriteSmall(ref h, "shield"); h.Number(secure); h.Close(Tag.Span);
                }
                h.Close(Tag.Span);
            }) { End = true, From = ColumnFrom.L, Width = ColumnWidth.Small },
        ];
        return new Table<HostSummary>([.. data.Hosts], columns, "overview.none")
        {
            LabelKey = "overview.machines", Explorer = true,
            Actions = (ref Html h, HostSummary x) =>
            {
                if (!x.Online) { for (var i = 0; i < 4; i++) RowAction.Gap(ref h); Manage(ref h, site, x); return; }
                RowAction.Link(ref h, "/performance?host=", x.Id, "", "nav.performance", "activity");
                RowAction.Link(ref h, "/processes?host=", x.Id, "", "nav.processes", "list");
                // the restart of a machine asks the right question itself; who may only update has the question of a restart the machine waits for
                // a container has no restart: the lock of the next place says why
                if (x.Container) RowAction.Gap(ref h);
                else if (act) RowAction.Link(ref h, "/machines/", x.Id, "/restart", "mb.restart", "restart", dialog: true);
                else if (update && (x.NeedsReboot || x.KernelWaits) && !x.Proxmox) RowAction.Link(ref h, "/updates/system:", x.Id, "/restart", "mb.restart", "restart", dialog: true);
                else RowAction.Gap(ref h);
                if (act && x.Shutdown != ShutdownLock.None) RowAction.Link(ref h, "/machines/", x.Id, "/shutdown", ShutdownRules.MenuKey(x.Shutdown), Ic.Lock, dialog: true);
                else if (act) RowAction.Link(ref h, "/machines/", x.Id, "/shutdown", "mb.shutdown", "power", dialog: true);
                else RowAction.Gap(ref h);
                Manage(ref h, site, x);
            },
        };
    }

    private static void Manage(ref Html h, string? site, HostSummary x)
    {
        if (site is not null) RowAction.Link(ref h, site + "/hosts/", x.Id, "", "host.manage", "sliders", newTab: true);
    }
}
