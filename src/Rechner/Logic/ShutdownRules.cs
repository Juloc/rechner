namespace Rechner.Hosts;

/// <summary>Why a machine cannot be shut down from here; None: it can.</summary>
public enum ShutdownLock { None, Guests, Docker, Unclear, Container }

/// <summary>
/// Which machines are never shut down from here: a container, one that other machines run on, and one that runs containers, because JulOS (and this app) may be among them and nothing tells which machine that is.
/// Told by what the machine's agent says and by the programs that run there, never by a name of a machine. What is not known counts as locked. Pure.
/// </summary>
public static class ShutdownRules
{
    // the start of the names as the kernel tells them (15 characters); "kvm" only whole, the kernel has threads of its own that begin so
    private static readonly string[] Containers = ["dockerd", "containerd", "podman", "conmon"], Guests = ["qemu-system", "pmxcfs", "pvedaemon"];

    /// <summary>From what the machine says about itself. <paramref name="proxmox"/> and <paramref name="docker"/>: null when it does not say.</summary>
    public static ShutdownLock Known(string os, bool? proxmox, bool? docker, bool container = false) =>
        container ? ShutdownLock.Container
        : proxmox == true || os.StartsWith("Proxmox", StringComparison.OrdinalIgnoreCase) ? ShutdownLock.Guests
        : docker == true ? ShutdownLock.Docker
        : proxmox is null || docker is null ? ShutdownLock.Unclear
        : ShutdownLock.None;

    /// <summary>The answer before an order: the machine's own word, and then its process list, which also shows containers without the system's Docker. A list that cannot be read or is cut proves nothing.</summary>
    public static ShutdownLock Before(HostSummary host, HostReading<ProcessInfo>? processes)
    {
        if (host.Shutdown != ShutdownLock.None) return host.Shutdown;
        if (processes is null) return ShutdownLock.Unclear;
        if (processes.Rows.Any(p => p.Name == "kvm" || Is(p.Name, Guests))) return ShutdownLock.Guests;
        if (processes.Rows.Any(p => Is(p.Name, Containers))) return ShutdownLock.Docker;
        return processes.Problem != HostProblem.None || !processes.Complete || processes.Rows.Count == 0 ? ShutdownLock.Unclear : ShutdownLock.None;
    }

    private static bool Is(string name, string[] programs) => programs.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    /// <summary>The code of the refusal; its text (<c>err.sys.…</c>) is the sentence a person reads.</summary>
    public static string Code(ShutdownLock why) => "no_off_" + why.ToString().ToLowerInvariant();

    /// <summary>What stands in a menu in place of the shutdown.</summary>
    public static string MenuKey(ShutdownLock why) => "mb." + Code(why);
}
