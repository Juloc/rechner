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

    public int UpdatesOpen => _last?.UpdatesOpen ?? 0;

    public async ValueTask<HostReading<HostSummary>> Hosts() => await Pick() is { } s ? await s.Hosts() : HostReading<HostSummary>.Failed(await None());

    public async ValueTask<PerformanceData?> Performance(string hostId) => await Pick() is { } s ? await s.Performance(hostId) : null;

    public async ValueTask<HostReading<ProcessInfo>> Processes(string hostId) => await Pick() is { } s ? await s.Processes(hostId) : HostReading<ProcessInfo>.Failed(await None());

    public async ValueTask<Sample?> Sample(string hostId) => await Pick() is { } s ? await s.Sample(hostId) : null;

    public async ValueTask<HostReading<MachineService>> Services(string hostId) => await Pick() is { } s ? await s.Services(hostId) : HostReading<MachineService>.Failed(await None());

    public async ValueTask<IReadOnlyList<HostUpdates>> Updates() => await Pick() is { } s ? await s.Updates() : [];

    public async ValueTask<OverviewData> Overview() => await Pick() is { } s ? await s.Overview() : new([], [], [], -1, await None());
}
