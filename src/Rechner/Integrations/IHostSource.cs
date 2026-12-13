using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

/// <summary>
/// Where the machines and what they report come from. Every call names the JulOS person (<c>hub_sub</c>) it is made for: a person sees only the machines JulOS assigns to them, and an id of a machine that is not in their list is unknown to them (the owner's decision of 10 December). Slice 1 has one source, <see cref="FakeHosts"/> (made-up machines); the link to JulOS (slice 3) is a second one behind the same interface, so no page knows
/// which it is asking. Every method answers from what the source holds in memory or asks once; a page never calls a machine itself.
/// </summary>
public interface IHostSource
{
    /// <summary>How many updates are open on all machines, from memory with no wait: the badge of the menu asks it on every page (<see cref="IMenuBadges"/> must not await).</summary>
    int UpdatesOpen(string? person);

    /// <summary>The machines in the order the person sees them. When the source cannot tell (no JulOS, JulOS away, not permitted) the rows are empty and the problem says why; a machine without an agent or that is off is a row with its own <see cref="HostSummary.Problem"/>.</summary>
    ValueTask<HostReading<HostSummary>> Hosts(string? person);

    /// <summary>Everything the performance page shows of one machine; null for an unknown id. A machine that is off has no tiles.</summary>
    ValueTask<PerformanceData?> Performance(string? person, string hostId);

    /// <summary>The processes of one machine as a tree in depth-first order (the parent before its children); empty for a machine that is off or unknown, with the problem (an agent too old to know the path, not permitted ...) when there is one.</summary>
    ValueTask<HostReading<ProcessInfo>> Processes(string? person, string hostId);

    /// <summary>The reading of one machine for the history now (the sampler asks it every 5 or 60 seconds); null for a machine that is off or unknown.</summary>
    ValueTask<Sample?> Sample(string? person, string hostId);

    ValueTask<HostReading<MachineService>> Services(string? person, string hostId);

    /// <summary>The open updates of every machine, with the machines that have none or are off.</summary>
    ValueTask<IReadOnlyList<HostUpdates>> Updates(string? person);

    /// <summary>What needs a look across the machines: must be done, and risky.</summary>
    ValueTask<OverviewData> Overview(string? person);

    /// <summary>Restarts (<see cref="ActionKind.Reboot"/>) or shuts down (<see cref="ActionKind.Poweroff"/>) a machine through its agent (needs the word <c>reboot</c> on the machine). Null for an id that is not in the person's list: nothing is sent for it.</summary>
    ValueTask<ActionOutcome?> Power(string? person, string hostId, ActionKind kind);

    /// <summary>Starts, stops or restarts one service of a machine through its agent (needs the word <c>services</c> on the machine); <paramref name="unit"/> is its name as the agent lists it. Null for an id that is not in the person's list.</summary>
    ValueTask<ActionOutcome?> ControlService(string? person, string hostId, ActionKind kind, string unit);
}

/// <summary>The badge of the menu: the number of open updates on the Updates place (the owner missed it on the tab, 10 December). From the source's memory, never a wait.</summary>
public sealed class RechnerBadges(IHostSource source, IHubPerson people) : IMenuBadges
{
    public MenuBadge For(Place place, Base.Service.Caller caller) => place.Path == "/updates" ? MenuBadge.Of(source.UpdatesOpen(people.Known(caller.UserId))) : MenuBadge.None;
}
