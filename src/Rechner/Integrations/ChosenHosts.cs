using Microsoft.Extensions.Hosting;
using Rechner.Hosts;

namespace Rechner;

/// <summary>Whether the made-up machines may stand in when JulOS is not connected: true in development (and in the tests that say so), false in production. One value, set at the start.</summary>
public sealed record FakeAllowed(bool Value)
{
    public static FakeAllowed Of(IHostEnvironment env) => new(env.IsDevelopment());
}

/// <summary>
/// The one source the app uses (docs/DESIGN.md, slice 3): <see cref="JulosHosts"/> when the hub connection holds the rights <c>hosts</c> and <c>agent</c>; else the made-up machines of <see cref="FakeHosts"/> in development; else (production without
/// JulOS) none, and every page says so (<see cref="HostProblem.NoJulos"/>). The choice is made at every call, so connecting to JulOS in the settings takes effect on the next page without a restart.
/// </summary>
public sealed class ChosenHosts(IHubLink link, JulosHosts julos, FakeHosts fake, FakeAllowed allowed) : IHostSource
{
    private volatile IHostSource? _last;

    private async ValueTask<IHostSource?> Pick()
    {
        var door = await link.Open();
        IHostSource? chosen = door is { Ready: true } ? julos : allowed.Value ? fake : null;
        _last = chosen;
        return chosen;
    }

    /// <summary>A production installation without JulOS has no machine; a connection without the rights is not permitted, not "no JulOS".</summary>
    private async ValueTask<HostProblem> None() => await link.Open() is null ? HostProblem.NoJulos : HostProblem.NotPermitted;

    public int UpdatesOpen(string? person) => _last?.UpdatesOpen(person) ?? 0;

    public async ValueTask<HostReading<HostSummary>> Hosts(string? person) => await Pick() is { } s ? await s.Hosts(person) : HostReading<HostSummary>.Failed(await None());

    public async ValueTask<HostReading<HostSummary>> UpdateHosts(string? person) => await Pick() is { } s ? await s.UpdateHosts(person) : HostReading<HostSummary>.Failed(await None());

    public async ValueTask<PerformanceData?> Performance(string? person, string hostId) => await Pick() is { } s ? await s.Performance(person, hostId) : null;

    public async ValueTask<HostReading<ProcessInfo>> Processes(string? person, string hostId) => await Pick() is { } s ? await s.Processes(person, hostId) : HostReading<ProcessInfo>.Failed(await None());

    public async ValueTask<Sample?> Sample(string? person, string hostId) => await Pick() is { } s ? await s.Sample(person, hostId) : null;

    public async ValueTask<HostReading<MachineService>> Services(string? person, string hostId) => await Pick() is { } s ? await s.Services(person, hostId) : HostReading<MachineService>.Failed(await None());

    public async ValueTask<IReadOnlyList<HostUpdates>> Updates(string? person) => await Pick() is { } s ? await s.Updates(person) : [];

    public async ValueTask<HostUpdates?> ReadPackages(string? person, string hostId) => await Pick() is { } s ? await s.ReadPackages(person, hostId) : null;

    public async ValueTask<OrderResult> RefreshLists(string? person, string hostId, CancellationToken ct) => await Pick() is { } s ? await s.RefreshLists(person, hostId, ct) : OrderResult.Refused;

    public async ValueTask<OrderResult> InstallAll(string? person, string hostId, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.InstallAll(person, hostId, jobId, ct) : OrderResult.Refused;

    public async ValueTask<OrderResult> Repair(string? person, string hostId, string jobId, CancellationToken ct) => await Pick() is { } s ? await s.Repair(person, hostId, jobId, ct) : OrderResult.Refused;

    public async ValueTask<HostReading<AgentJob>> Jobs(string? person, string hostId, CancellationToken ct) => await Pick() is { } s ? await s.Jobs(person, hostId, ct) : HostReading<AgentJob>.Failed(await None());

    public async ValueTask<OverviewData> Overview(string? person) => await Pick() is { } s ? await s.Overview(person) : new([], [], [], -1, await None());
}
