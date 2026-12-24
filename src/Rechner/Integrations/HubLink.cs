using Base.Accounts;

namespace Rechner;

/// <summary>
/// Where and with which key this app calls JulOS (the hub). What the key may do is JulOS's answer to every call (401 without the right), never this app's own record of the connect: the owner gives the strong rights (hosts, agent, updates)
/// with a tap in JulOS AFTER an install from the store, and the record made at the install does not learn of it.
/// </summary>
public sealed record HubDoor(string Base, string Key)
{
    /// <summary>The address a person opens JulOS at (<see cref="Base"/> may be an inner one); null when it is not an https address.</summary>
    public string? Site { get; init; }

    /// <summary>The rights this app asks of JulOS (<c>BaseAppOptions.HubScopes</c>, decision 416): the list of machines, requests to their agents, the updates of apps and agents.</summary>
    public const string Hosts = "hosts", Agent = "agent", Updates = "updates";
}

/// <summary>The connection to JulOS as the base keeps it (one connection for all rights, decision 416); null when this app is not connected. Behind an interface so a test stands a made-up JulOS in its place.</summary>
public interface IHubLink
{
    ValueTask<HubDoor?> Open(CancellationToken ct = default);
}

/// <summary>
/// The base's answer: <see cref="AppConnections.GetAsync"/> for the hub's address (<see cref="IHubKeySource"/>), which hands the key out only while the stored hub connection still holds exactly that key. The key never leaves this class but in
/// <see cref="HubDoor"/>, and <see cref="JulosHosts"/> sends it only to <see cref="HubDoor.Base"/>.
/// </summary>
public sealed class BaseHubLink(AppConnections connections, IHubKeySource keys, TimeProvider time) : IHubLink
{
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(5);     // a page asks several times; connecting in the settings shows within seconds
    private (DateTimeOffset At, HubDoor? Door)? _last;

    public async ValueTask<HubDoor?> Open(CancellationToken ct = default)
    {
        if (_last is { } last && time.GetUtcNow() - last.At < Keep) return last.Door;
        var (url, _, _) = await keys.GetAsync(ct);
        HubDoor? door = url is null || await connections.GetAsync(url, ct) is not { } connection ? null : new HubDoor(connection.Base, connection.Key) { Site = url.StartsWith("https://", StringComparison.Ordinal) ? url.TrimEnd('/') : null };
        _last = (time.GetUtcNow(), door);
        return door;
    }
}

/// <summary>The JulOS person (<c>X-JulOS-Person</c>: the <c>sub</c> the sign-in centre gave) of a signed-in person; null when that person did not sign in through JulOS. Everybody sees only the machines JulOS assigns to their own <c>sub</c>.</summary>
public interface IHubPerson
{
    ValueTask<string?> Sub(Guid userId, Base.Data.SqlScope sql, CancellationToken ct = default);

    /// <summary>The same for a service that holds no connection of the request (an execute service, which calls another server): read on a connection of its own.</summary>
    ValueTask<string?> SubOwn(Guid userId, CancellationToken ct = default);

    /// <summary>The sub from memory with no wait (the badge of the menu must not await); null when not read yet or none.</summary>
    string? Known(Guid userId);

    /// <summary>The subs of all active people that signed in through JulOS (the sampler reads the union of their machines).</summary>
    ValueTask<IReadOnlyList<string>> All(CancellationToken ct = default);

    /// <summary>The same people with their account here (what they skipped hangs on it).</summary>
    ValueTask<IReadOnlyList<(Guid User, string Sub)>> Users(CancellationToken ct = default);
}
