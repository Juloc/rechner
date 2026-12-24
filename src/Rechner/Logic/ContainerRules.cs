namespace Rechner.Hosts;

/// <summary>
/// Which machine a container runs on: the one of the same list that is no container and runs the same start of the kernel. When one of the two does not tell its mark: the same moment of start, kernel, processors and memory.
/// Exactly one match, or none. Pure.
/// </summary>
public static class ContainerRules
{
    private static readonly TimeSpan SameStart = TimeSpan.FromSeconds(10);

    public static IReadOnlyList<HostSummary> Link(IReadOnlyList<HostSummary> hosts) => [.. hosts.Select(h => h.Container && Carrier(h, hosts) is { } under ? h with { CarrierId = under.Id, Carrier = under.Name } : h)];

    private static HostSummary? Carrier(HostSummary box, IReadOnlyList<HostSummary> hosts) =>
        box is { Online: true, Boot: { } mine } && hosts.Where(h => !h.Container && h.Online && h.Boot is { } its && Same(mine, its)).Take(2).ToList() is [var one] ? one : null;

    private static bool Same(MachineBoot a, MachineBoot b) => a.BootId is not null && b.BootId is not null
        ? a.BootId == b.BootId
        : (a.Started - b.Started).Duration() <= SameStart && a.Kernel == b.Kernel && a.Cpus == b.Cpus && a.MemBytes == b.MemBytes;
}
