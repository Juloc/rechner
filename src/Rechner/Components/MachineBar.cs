using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

// stopgap: belongs in base (CODE-07). The bar over the pages of one machine (the owner's decision 7 of 10 December): the machine switch, what the machine is (system and kernel, cores, memory, free disk, how long it has run),
// the Live mark and the two icons that ask before they restart or shut it down (only with <c>rechner.act</c>). On the pages of all machines it says how many there are and how many are on.

/// <summary>The machine bar. <paramref name="path"/> is the page it stands on: a machine of the switch is a link to the same page with <c>?host=</c>, so it works without script.</summary>
public sealed class MachineBar(Machines machines, string path, bool act) : IComponent
{
    private static void Item(ref Html h, string key, params (string Name, string Value)[] values)
    {
        h.Open(Tag.Span); h.Class("mb-i"u8); h.T(key, values); h.Close(Tag.Span);
    }

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("mbar"u8);
        if (machines.Selected is { } host)
        {
            var chips = machines.All.Select(m => new Chip(path + "?host=" + m.Id, null, m.Id == host.Id, m.Name, "monitor")).ToArray();
            new Chips("machine.switch", chips).Write(ref h);
            if (host.Online)
            {
                h.Open(Tag.Span); h.Class("mb-facts"u8);
                Item(ref h, "mb.system", ("os", host.Os), ("kernel", host.Kernel));
                Item(ref h, "mb.cores", ("n", host.Cores.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                Item(ref h, "mb.memory", ("gb", Fmt.Gb(ref h, host.MemTotalGb)));
                Item(ref h, "mb.disk", ("free", Fmt.Number(ref h, host.DiskFreeGb, 0)), ("total", Fmt.Number(ref h, host.DiskTotalGb, 0)));
                Item(ref h, "mb.uptime", ("n", host.UptimeDays.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                h.Close(Tag.Span);
            }
            else { h.Open(Tag.Span); h.Class("mb-facts"u8); Item(ref h, host.Problem == HostProblem.NoAgent ? "mb.no_agent" : "mb.is_off"); h.Close(Tag.Span); }
        }
        else
        {
            var on = machines.All.Count(m => m.Online);
            h.Open(Tag.Span); h.Class("mb-name"u8); Icon.Write(ref h, "monitor"); h.T("mb.all", "n", machines.All.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span);
            Item(ref h, "mb.count", ("on", on.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("off", (machines.All.Count - on).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        h.Open(Tag.Span); h.Class("grow"u8); h.Close(Tag.Span);
        if (!machines.Failed && machines.Selected is null or { Online: true, Problem: HostProblem.None }) { h.Open(Tag.Span); h.Class("mb-live"u8); h.Open(Tag.I); h.Close(Tag.I); h.T("mb.live"); h.Close(Tag.Span); }
        if (machines.Selected is { Online: true })
        {
            h.Open(Tag.Span); h.Class("mb-ic"u8);
            var on = machines.Selected;
            var from = "?from=" + path.TrimStart('/');
            var id = Uri.EscapeDataString(on.Id);
            // only a person who may act has them: an empty place else
            if (!act) { RowAction.Gap(ref h); RowAction.Gap(ref h); }
            else
            {
                // a restart the machine waits for has its own question
                var waits = on.NeedsReboot && !on.Os.StartsWith("Proxmox", StringComparison.OrdinalIgnoreCase);
                IconLink(ref h, waits ? "/updates/system:" + id + "/restart" + from : "/machines/" + id + "/restart" + from, "refresh", "mb.restart");
                var free = on.Shutdown == ShutdownLock.None;
                IconLink(ref h, "/machines/" + id + "/shutdown" + from, free ? "power" : Ic.Lock, free ? "mb.shutdown" : ShutdownRules.MenuKey(on.Shutdown));
            }
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
    }

    private static void IconLink(ref Html h, string to, string icon, string labelKey)
    {
        h.Use("c/DialogHost.js");
        h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("quiet"u8); h.Class("icon-only"u8); h.Set(Attr.Href, to); h.Flag(Attr.DataDialog); h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey);
        Base.Ui.Icon.Write(ref h, icon);
        h.Close(Tag.A);
    }
}
