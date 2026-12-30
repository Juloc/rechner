using System.Collections.Concurrent;
using Base.Data;
using Npgsql;

namespace Rechner;

/// <summary>
/// The JulOS person of each signed-in person: <c>users.hub_sub</c> of the base's accounts, the key of <c>X-JulOS-Person</c> (the owner's decision of 10 December: everybody sees only their own machines, as JulOS assigns them).
/// A person who did not sign in through JulOS has no <c>sub</c> and so no machines. The base has no public reader of the <c>sub</c>: these two statements read the base's table (a gap, CODE-07).
/// Kept for a minute in memory per person, so a page, the badge of the menu and the sampler do not ask on every reading.
/// </summary>
public sealed class HubPeople(NpgsqlDataSource db, TimeProvider time) : IHubPerson
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, string? Sub)> _known = new();
    private (DateTimeOffset At, IReadOnlyList<(Guid User, string Sub)> Users)? _all;

    public async ValueTask<string?> Sub(Guid userId, SqlScope sql, CancellationToken ct = default)
    {
        if (_known.TryGetValue(userId, out var last) && time.GetUtcNow() - last.At < Keep) return last.Sub;
        // in the request's own scope (its reads share one connection, PERF-02), by the id of the signed-in person
        var found = (await sql.QueryAsync("select hub_sub from users where id = $1 and hub_sub is not null and state = 'active' and hub_ended_at is null", r => r.GetString(0), ct, userId)).FirstOrDefault();
        _known[userId] = (time.GetUtcNow(), found);
        return found;
    }

    public async ValueTask<string?> SubOwn(Guid userId, CancellationToken ct = default)
    {
        if (_known.TryGetValue(userId, out var last) && time.GetUtcNow() - last.At < Keep) return last.Sub;
        await using var cmd = db.CreateCommand("select hub_sub from users where id = $1 and hub_sub is not null and state = 'active' and hub_ended_at is null");
        cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
        var found = await cmd.ExecuteScalarAsync(ct) as string;
        _known[userId] = (time.GetUtcNow(), found);
        return found;
    }

    public string? Known(Guid userId) => _known.TryGetValue(userId, out var last) ? last.Sub : null;

    public async ValueTask<IReadOnlyList<string>> All(CancellationToken ct = default) => [.. (await Users(ct)).Select(u => u.Sub)];

    public async ValueTask<IReadOnlyList<(Guid User, string Sub)>> Users(CancellationToken ct = default)
    {
        if (_all is { } kept && time.GetUtcNow() - kept.At < Keep) return kept.Users;
        await using var cmd = db.CreateCommand("select id, hub_sub from users where hub_sub is not null and state = 'active' and hub_ended_at is null order by created_at, id");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var users = new List<(Guid, string)>();
        while (await reader.ReadAsync(ct)) users.Add((reader.GetGuid(0), reader.GetString(1)));
        _all = (time.GetUtcNow(), users);
        return users;
    }
}
