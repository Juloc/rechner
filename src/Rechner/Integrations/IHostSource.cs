using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

/// <summary>
/// Where the machines and what they report come from. Slice 1 has one source, <see cref="FakeHosts"/> (made-up machines); the link to JulOS (slice 3) is a second one behind the same interface, so no page knows
/// which it is asking. Every method answers from what the source holds in memory or asks once; a page never calls a machine itself.
/// </summary>
public interface IHostSource
{
    /// <summary>How many updates are open on all machines, from memory with no wait: the badge of the menu asks it on every page (<see cref="IMenuBadges"/> must not await).</summary>
    int UpdatesOpen { get; }

    /// <summary>The machines in the order the person sees them. When the source cannot tell (no JulOS, JulOS away, not permitted) the rows are empty and the problem says why; a machine without an agent or that is off is a row with its own <see cref="HostSummary.Problem"/>.</summary>
    ValueTask<HostReading<HostSummary>> Hosts();

    /// <summary>Everything the performance page shows of one machine; null for an unknown id. A machine that is off has no tiles.</summary>
    ValueTask<PerformanceData?> Performance(string hostId);

    /// <summary>The processes of one machine as a tree in depth-first order (the parent before its children); empty for a machine that is off or unknown, with the problem (an agent too old to know the path, not permitted ...) when there is one.</summary>
    ValueTask<HostReading<ProcessInfo>> Processes(string hostId);

    /// <summary>The reading of one machine for the history now (the sampler asks it every 5 or 60 seconds); null for a machine that is off or unknown.</summary>
    ValueTask<Sample?> Sample(string hostId);

    ValueTask<HostReading<MachineService>> Services(string hostId);

    /// <summary>The open updates of every machine, with the machines that have none or are off.</summary>
    ValueTask<IReadOnlyList<HostUpdates>> Updates();

    /// <summary>What needs a look across the machines: must be done, and risky.</summary>
    ValueTask<OverviewData> Overview();
}

/// <summary>The badge of the menu: the number of open updates on the Updates place (the owner missed it on the tab, 10 December). From the source's memory, never a wait.</summary>
public sealed class RechnerBadges(IHostSource source) : IMenuBadges
{
    public MenuBadge For(Place place, Base.Service.Caller caller) => place.Path == "/updates" ? MenuBadge.Of(source.UpdatesOpen) : MenuBadge.None;
}
