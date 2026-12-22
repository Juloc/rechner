using Rechner.Updates;

namespace Rechner;

/// <summary>
/// The updates of apps, agents and JulOS itself that wait, and how one is started and followed. Every call names the JulOS person it is made for. The system packages of the machines are not here: they come from <see cref="IHostSource.Updates"/>.
/// </summary>
public interface IUpdateSource
{
    ValueTask<UpdateListing> List(string? person, CancellationToken ct = default);
    /// <summary>How many updates of the last list read for this person wait or run; from memory, never a wait.</summary>
    int Waiting(string? person);

    ValueTask<UpdateStart> Start(string? person, string id, CancellationToken ct = default);

    /// <summary>A skip the source holds itself is taken back ("show after all"); a real source holds none.</summary>
    void Shown(string? person, string id) { }

    /// <summary>The job; null when it cannot be read or does not exist.</summary>
    ValueTask<UpdateJob?> Job(string? person, Guid jobId, CancellationToken ct = default);
}

/// <summary>
/// The one update source the app uses, chosen at every call like <see cref="ChosenHosts"/>: JulOS when the connection holds the right <c>updates</c>; a connection without it (hosts and agent only) shows no apps and agents and says to connect again;
/// without a usable connection the made-up updates in development, else none.
/// </summary>
public sealed class ChosenUpdates(IHubLink link, JulosUpdates julos, FakeUpdates fake, FakeAllowed allowed) : IUpdateSource
{
    private volatile IUpdateSource? _last;

    public int Waiting(string? person) => _last?.Waiting(person) ?? 0;

    private async ValueTask<(IUpdateSource? Source, UpdateProblem Problem)> Pick(CancellationToken ct)
    {
        var door = await link.Open(ct);
        if (door is not null && door.Scopes.Contains(HubDoor.Updates)) return (_last = julos, UpdateProblem.None);
        if (door is { Ready: true }) return (null, UpdateProblem.NoRight);
        if (allowed.Value) return (_last = fake, UpdateProblem.None);
        return (null, door is null ? UpdateProblem.NotConnected : UpdateProblem.NoRight);
    }

    public void Shown(string? person, string id) => _last?.Shown(person, id);

    public async ValueTask<UpdateListing> List(string? person, CancellationToken ct = default) =>
        await Pick(ct) is { Source: { } s } ? await s.List(person, ct) : UpdateListing.Failed((await Pick(ct)).Problem);

    public async ValueTask<UpdateStart> Start(string? person, string id, CancellationToken ct = default) =>
        await Pick(ct) is { Source: { } s } ? await s.Start(person, id, ct) : UpdateStart.No("not_permitted");

    public async ValueTask<UpdateJob?> Job(string? person, Guid jobId, CancellationToken ct = default) =>
        await Pick(ct) is { Source: { } s } ? await s.Job(person, jobId, ct) : null;
}
