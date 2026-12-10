using Npgsql;

namespace Rechner;

/// <summary>
/// The installation's JulOS person: the oldest active person that signed in through JulOS (<c>users.hub_sub</c> of the base's accounts), an administrator first. The machines of JulOS belong to that person and the installation shows them to everybody
/// who holds <c>rechner.read</c> (the same rule as for the history, docs/DECISIONS.md: the rows are the installation's, not a person's). The base has no public reader of the <c>sub</c>: this one statement reads the base's table (a gap, CODE-07).
/// Kept for a minute in memory so the sampler and a page do not ask on every reading.
/// </summary>
public sealed class HubPeople(NpgsqlDataSource db, TimeProvider time) : IHubPerson
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(1);
    private (DateTimeOffset At, string? Sub)? _last;

    public async ValueTask<string?> Sub(CancellationToken ct = default)
    {
        if (_last is { } last && time.GetUtcNow() - last.At < Keep) return last.Sub;
        await using var cmd = db.CreateCommand("select hub_sub from users where hub_sub is not null and state = 'active' order by ('admin' = any(roles)) desc, created_at, id limit 1");
        var found = await cmd.ExecuteScalarAsync(ct) as string;
        _last = (time.GetUtcNow(), found);
        return found;
    }
}
