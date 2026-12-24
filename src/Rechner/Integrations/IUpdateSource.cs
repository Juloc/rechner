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
/// The one update source the app uses, chosen at every call like <see cref="ChosenHosts"/>: JulOS when this app is connected (without the right <c>updates</c> JulOS refuses, and the page shows no apps and agents and says how the right is given);
/// without a connection the made-up updates in development, else none.
/// </summary>
public sealed class ChosenUpdates(IHubLink link, JulosUpdates julos, FakeUpdates fake, FakeAllowed allowed, IHostSource hosts, StartedUpdates started) : IUpdateSource
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _left = new();
    private volatile IUpdateSource? _last;

    public int Waiting(string? person) => _last is { } s ? person is not null && s == julos && _left.TryGetValue(person, out var n) ? n : s.Waiting(person) : 0;

    private async ValueTask<(IUpdateSource? Source, UpdateProblem Problem)> Pick(CancellationToken ct)
    {
        var door = await link.Open(ct);
        if (door is not null) return (_last = julos, UpdateProblem.None);       // without the right, or an older JulOS, its answer says so (NoRight)
        return allowed.Value ? (_last = fake, UpdateProblem.None) : (null, UpdateProblem.NotConnected);
    }

    public void Shown(string? person, string id) => _last?.Shown(person, id);

    public async ValueTask<UpdateListing> List(string? person, CancellationToken ct = default) =>
        await Pick(ct) is { Source: { } s } ? started.Over(person, s == julos ? await Checked(person, await s.List(person, ct), ct) : await s.List(person, ct)) : UpdateListing.Failed((await Pick(ct)).Problem);

    // the store's note of what runs is not trusted: the machine with Docker is asked (RunningVersions)
    private async ValueTask<UpdateListing> Checked(string? person, UpdateListing list, CancellationToken ct)
    {
        if (list.Problem != UpdateProblem.None || person is null) return list;
        if (list.Items.Any(RunningVersions.Checked))
        {
            var machine = BoardRules.DockerMachine((await hosts.Hosts(person)).Rows);
            var running = machine is null ? null : await hosts.Containers(person, machine.Id, ct);
            // without one machine with Docker there is nothing to compare with, as before
            list = running is not null ? list with { Items = RunningVersions.Check(list.Items, running) } : list with { Unchecked = machine is not null };
        }
        _left[person] = list.Items.Count(i => i.State is UpdateStates.Ready or UpdateStates.Running);
        return list;
    }

    public async ValueTask<UpdateStart> Start(string? person, string id, CancellationToken ct = default)
    {
        if (await Pick(ct) is not { Source: { } s }) return UpdateStart.No("not_permitted");
        var answer = await s.Start(person, id, ct);
        if (answer.JobId is { } job) started.Note(person, id, job);
        return answer;
    }

    public async ValueTask<UpdateJob?> Job(string? person, Guid jobId, CancellationToken ct = default) =>
        await Pick(ct) is { Source: { } s } ? await s.Job(person, jobId, ct) : null;
}
