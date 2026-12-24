using Base.Ui;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>
/// Where the machines and what they report come from. Every call names the JulOS person (<c>hub_sub</c>) it is made for: a person sees only the machines JulOS assigns to them, and an id of a machine that is not in their list is unknown to them (the owner's decision of 10 December). Slice 1 has one source, <see cref="FakeHosts"/> (made-up machines); the link to JulOS (slice 3) is a second one behind the same interface, so no page knows
/// which it is asking. Every method answers from what the source holds in memory or asks once; a page never calls a machine itself.
/// </summary>
public interface IHostSource
{
    /// <summary>How many machines have system packages waiting, from memory with no wait: the badge of the menu asks it on every page (<see cref="IMenuBadges"/> must not await).</summary>
    int UpdatesOpen(string? person);

    /// <summary>The machines in the order the person sees them. When the source cannot tell (no JulOS, JulOS away, not permitted) the rows are empty and the problem says why; a machine without an agent or that is off is a row with its own <see cref="HostSummary.Problem"/>.</summary>
    ValueTask<HostReading<HostSummary>> Hosts(string? person);

    /// <summary>The machines as the updates pages show them: the same list, except for the made-up machines, which show the ones of the agreed design there.</summary>
    ValueTask<HostReading<HostSummary>> UpdateHosts(string? person) => Hosts(person);

    /// <summary>The same list for a view of one machine: only <paramref name="hostId"/> is read from its agent ("" reads none), the others are what is in memory, or only whether their agent is connected. A source that reads nothing answers <see cref="Hosts"/>.</summary>
    ValueTask<HostReading<HostSummary>> HostsFor(string? person, string hostId) => Hosts(person);

    /// <summary>Everything the performance page shows of one machine; null for an unknown id. A machine that is off has no tiles.</summary>
    ValueTask<PerformanceData?> Performance(string? person, string hostId);

    /// <summary>The processes of one machine as a tree in depth-first order (the parent before its children); empty for a machine that is off or unknown, with the problem (an agent too old to know the path, not permitted ...) when there is one.</summary>
    ValueTask<HostReading<ProcessInfo>> Processes(string? person, string hostId);

    /// <summary>The reading of one machine for the history now (the sampler asks it every 5 or 60 seconds); null for a machine that is off or unknown.</summary>
    ValueTask<Sample?> Sample(string? person, string hostId);

    ValueTask<HostReading<MachineService>> Services(string? person, string hostId);

    /// <summary>The open updates of every machine, with the machines that have none or are off.</summary>
    ValueTask<IReadOnlyList<HostUpdates>> Updates(string? person);

    /// <summary>Reads the packages of one of the person's machines anew (the kept reading is dropped first); null for a machine that is not in their list.</summary>
    ValueTask<HostUpdates?> ReadPackages(string? person, string hostId);

    /// <summary>Asks the agent of one machine to refresh its package lists. Only a machine of the person's own list; the kept packages of it are dropped.</summary>
    ValueTask<OrderResult> RefreshLists(string? person, string hostId, CancellationToken ct);

    /// <summary>Orders "install all system updates" as job <paramref name="jobId"/> (32 lower hex; the agent runs a job once). Only a machine of the person's own list; the kept packages of it are dropped.</summary>
    ValueTask<OrderResult> InstallAll(string? person, string hostId, string jobId, CancellationToken ct);

    /// <summary>Orders the repair of half set up packages as job <paramref name="jobId"/>, under the same rules as <see cref="InstallAll"/>.</summary>
    ValueTask<OrderResult> Repair(string? person, string hostId, string jobId, CancellationToken ct);

    /// <summary>The agent's last jobs of one machine; a problem when they cannot be read.</summary>
    ValueTask<HostReading<AgentJob>> Jobs(string? person, string hostId, CancellationToken ct);

    /// <summary>What one machine says about its restart; null for a machine that is not in the person's list. <see cref="HostProblem.TooOld"/>: its agent has no restart path.</summary>
    ValueTask<RestartReading?> ReadRestart(string? person, string hostId, CancellationToken ct);

    /// <summary>Orders the restart as job <paramref name="jobId"/>, with the waiting kernel first when <paramref name="kernel"/>. Only a machine of the person's own list.</summary>
    ValueTask<RestartOrder> Restart(string? person, string hostId, string jobId, bool kernel, CancellationToken ct);

    /// <summary>Orders the way back again for the containers a restart left missing.</summary>
    ValueTask<RestartOrder> RepairRestart(string? person, string hostId, string jobId, CancellationToken ct);

    /// <summary>The containers of one machine; null when they cannot be read (no agent, no access to Docker, a cut list).</summary>
    ValueTask<IReadOnlyList<HostContainer>?> Containers(string? person, string hostId, CancellationToken ct) => new((IReadOnlyList<HostContainer>?)null);

    /// <summary>The services as they were last read, with no call; null when they were never read.</summary>
    IReadOnlyList<MachineService>? ServicesKnown(string? person, string hostId);

    /// <summary>Orders the machine to shut down as job <paramref name="jobId"/>. Only a machine of the person's own list.</summary>
    ValueTask<RestartOrder> PowerOff(string? person, string hostId, string jobId, CancellationToken ct);

    /// <summary>Orders the machine to restart now, as it is (without the restart row's steps), as job <paramref name="jobId"/>.</summary>
    ValueTask<RestartOrder> Reboot(string? person, string hostId, string jobId, CancellationToken ct);

    /// <summary>Orders one service of the machine to restart; the answer comes when the agent is done with it.</summary>
    ValueTask<RestartOrder> RestartService(string? person, string hostId, string unit, string jobId, CancellationToken ct);

    /// <summary>Machines with their history made up as a whole (the made-up set of the first page), with the case named <paramref name="name"/>; null for a source whose history is read from the database.</summary>
    IReadOnlyList<MachineFacts>? MadeUpFacts(string? name) => null;
}

/// <summary>
/// The badge of the menu on the Updates place (the owner missed it on the tab, 10 December): the rows that wait, the number the head of the page says (one per app or agent update and one per machine with system packages), from memory, never a wait.
/// </summary>
public sealed class RechnerBadges(IHostSource source, IUpdateSource updates, IHubPerson people, Updates.WaitingCounts counts) : IMenuBadges
{
    public MenuBadge For(Place place, Base.Service.Caller caller)
    {
        if (place.Path != "/updates") return MenuBadge.None;
        var person = people.Known(caller.UserId);
        // one count: amber while a security update waits, else the app's colour
        return MenuBadge.Of(counts.Get(person) ?? Math.Max(0, source.UpdatesOpen(person) + updates.Waiting(person) - counts.Skipped(person)), counts.Security(person) ? MenuBadgeTone.Amber : MenuBadgeTone.Accent);
    }
}
