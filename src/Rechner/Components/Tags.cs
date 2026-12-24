using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

/// <summary>The tags of the pages: a state is a word with an icon, never a colour alone (UI-RULES C2). Each one is the base's <see cref="Badge"/> or <see cref="StateTag"/> with the page's words, written straight into a cell.</summary>
public static class Tags
{
    public static void Process(ref Html h, ProcState s)
    {
        switch (s)
        {
            case ProcState.Run: StateTag.Write(ref h, "ok", "state.run"); break;
            case ProcState.Sleep: Badge.Write(ref h, "state.sleep", "no", "moon", true); break;
            case ProcState.Hang: Badge.Write(ref h, "state.hang", "danger", null, true); break;
            case ProcState.Ended: Badge.Write(ref h, "state.ended", "no", "circle", true); break;
            default: Badge.Write(ref h, "state.zombie", "warn", null, true); break;
        }
    }

    public static void Service(ref Html h, ServiceState s)
    {
        switch (s)
        {
            case ServiceState.Run: StateTag.Write(ref h, "ok", "state.running"); break;
            case ServiceState.Fail: Badge.Write(ref h, "state.failed", "danger", null, true); break;
            case ServiceState.Start: Badge.Write(ref h, "state.starting", "warn", "refresh", true); break;
            default: Badge.Write(ref h, "state.off", "no", "circle", true); break;
        }
    }

    public static void Host(ref Html h, HostState s)
    {
        switch (s)
        {
            case HostState.On: StateTag.Write(ref h, "ok", "host.online"); break;
            case HostState.Warn: Badge.Write(ref h, "host.warn", "warn", null, true); break;
            default: Badge.Write(ref h, "host.off", "no", "power", true); break;
        }
    }

    /// <summary>The kind of an update: security is amber like everywhere, the kernel amber too (it needs a restart), the rest quiet. A kind tag has no icon of its own: its word is the state.</summary>
    public static void Kind(ref Html h, PackageKind k)
    {
        switch (k)
        {
            case PackageKind.Security: Badge.Write(ref h, "kind.security", "warn", "", true); break;
            case PackageKind.Kernel: Badge.Write(ref h, "kind.kernel", "warn", "", true); break;
            default: Badge.Write(ref h, "kind.normal", "no", "", true); break;
        }
    }
}
