using Microsoft.Extensions.Hosting;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>Whether the made-up machines may stand in when JulOS is not connected: true in development (and in the tests that say so), false in production. One value, set at the start.</summary>
public sealed record FakeAllowed(bool Value)
{
    public static FakeAllowed Of(IHostEnvironment env) => new(env.IsDevelopment());
}

/// <summary>
/// The one source the app uses (docs/DESIGN.md, slice 3): <see cref="JulosHosts"/> when this app is connected to JulOS, which says itself what the key may do; else the made-up machines of <see cref="FakeHosts"/> in development; else (production without
/// JulOS) none, and every page says so (<see cref="HostProblem.NoJulos"/>). The choice is made at every call, so connecting to JulOS in the settings takes effect on the next page without a restart.
/// </summary>
public sealed class ChosenHosts(IHubLink link, JulosHosts julos, FakeHosts fake, FakeAllowed allowed) : IHostSource
{
    private volatile IHostSource? _last;

    private async ValueTask<IHostSource?> Pick()
    {
        var door = await link.Open();
        IHostSource? chosen = door is not null ? julos : allowed.Value ? fake : null;
        _last = chosen;
        return chosen;
    }

    /// <summary>A production installation without JulOS has no machine; a connection without the rights is JulOS's own refusal (<see cref="JulosHosts"/>).</summary>
    private static HostProblem None() => HostProblem.NoJulos;

    public int UpdatesOpen(string? person) => _last?.UpdatesOpen(person) ?? 0;

    public async ValueTask<HostReading<HostSummary>> Hosts(string? person) => await Pick() is { } s ? await s.Hosts(person) : HostReading<HostSummary>.Failed(None());

    public async ValueTask<HostReading<HostSummary>> HostsFor(string? person, string hostId) => await Pick() is { } s ? await s.HostsFor(person, hostId) : HostReading<HostSummary>.Failed(None());

    public async ValueTask<HostReading<HostSummary>> UpdateHosts(string? person) => await Pick() is { } s ? await s.UpdateHosts(person) : HostReading<HostSummary>.Failed(None());

    public async ValueTask<PerformanceData?> Performance(string? person, string hostId) => await Pick() is { } s ? await s.Performance(person, hostId) : null;

    public async ValueTask<HostReading<ProcessInfo>> Processes(string? person, string hostId) => await Pick() is { } s ? await s.Processes(person, hostId) : HostReading<ProcessInfo>.Failed(None());

    public async ValueTask<Sample?> Sample(string? person, string hostId) => await Pick() is { } s ? await s.Sample(person, hostId) : null;

    public async ValueTask<HostReading<MachineService>> Services(string? person, string hostId) => await Pick() is { } s ? await s.Services(person, hostId) : HostReading<MachineService>.Failed(None());

    public async ValueTask<IReadOnlyList<HostUpdates>> Updates(string? person) => await Pick() is { } s ? await s.Updates(person) : [];

    public async ValueTask<HostUpdates?> ReadPackages(string? person, string hostId) => await Pick() is { } s ? await s.ReadPackages(person, hostId) : null;

    public async ValueTask<OrderResult> RefreshLists(string? person, string hostId, CancellationToken ct) => await Pick() is { } s ? await s.RefreshLists(person, hostId, ct) : OrderResult.Refused;

    public async ValueTask<OrderResult> InstallAll(string? person, string hostId, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.InstallAll(person, hostId, jobId, ct) : OrderResult.Refused;

    public async ValueTask<OrderResult> Repair(string? person, string hostId, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.Repair(person, hostId, jobId, ct) : OrderResult.Refused;

    public async ValueTask<HostReading<AgentJob>> Jobs(string? person, string hostId, CancellationToken ct) => await Pick() is { } s ? await s.Jobs(person, hostId, ct) : HostReading<AgentJob>.Failed(None());

    public async ValueTask<RestartReading?> ReadRestart(string? person, string hostId, CancellationToken ct) => await Pick() is { } s ? await s.ReadRestart(person, hostId, ct) : null;

    public async ValueTask<RestartOrder> Restart(string? person, string hostId, string jobId, bool kernel, CancellationToken ct) => await Pick() is { } s ? await s.Restart(person, hostId, jobId, kernel, ct) : new(OrderResult.Refused);

    public async ValueTask<RestartOrder> RepairRestart(string? person, string hostId, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.RepairRestart(person, hostId, jobId, ct) : new(OrderResult.Refused);

    public async ValueTask<IReadOnlyList<HostContainer>?> Containers(string? person, string hostId, CancellationToken ct) => await Pick() is { } s ? await s.Containers(person, hostId, ct) : null;

    public IReadOnlyList<MachineService>? ServicesKnown(string? person, string hostId) => _last?.ServicesKnown(person, hostId);

    public async ValueTask<RestartOrder> PowerOff(string? person, string hostId, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.PowerOff(person, hostId, jobId, ct) : new(OrderResult.Refused);

    public async ValueTask<RestartOrder> Reboot(string? person, string hostId, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.Reboot(person, hostId, jobId, ct) : new(OrderResult.Refused);

    public async ValueTask<RestartOrder> RestartService(string? person, string hostId, string unit, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.RestartService(person, hostId, unit, jobId, ct) : new(OrderResult.Refused);

    // only the made-up machines have a made-up history
    public IReadOnlyList<MachineFacts>? MadeUpFacts(string? name) => _last == fake ? fake.MadeUpFacts(name) : null;
}
