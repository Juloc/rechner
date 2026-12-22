using System.Text.Json;
using Base.Data;
using Npgsql;

namespace Rechner.Updates;

/// <summary>The statements of the table <c>system_updates</c>. A caller names only machines of the person's own list (DATA-03, docs/DECISIONS.md); the worker reads every open row.</summary>
public static class SystemUpdates
{
    private const string Columns = "id, host_id, sub, started_by, started_at, ended_at, packages::text, done, total, state, code, restart";

    private static SystemRun Map(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
        JsonSerializer.Deserialize<List<RunPackage>>(r.GetString(6)) ?? [], r.GetInt32(7), r.GetInt32(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.GetBoolean(11));

    /// <summary>Writes a new open row; false when the machine already has one (the database decides).</summary>
    public static async Task<bool> Open(SqlTx tx, SystemRun run, CancellationToken ct) =>
        await tx.ExecAsync(
            "insert into system_updates (id, host_id, sub, started_by, started_at, packages, total, restart) values ($1, $2, $3, $4, $5, $6::jsonb, $7, $8) on conflict (host_id) where state = 'running' do nothing",
            ct, run.Id, run.HostId, run.Sub, run.StartedBy, run.StartedAt.ToUniversalTime(), JsonSerializer.Serialize(run.Packages), run.Total, run.Restart) == 1;

    /// <summary>The newest install of each of these machines (at most one per machine).</summary>
    public static async ValueTask<IReadOnlyDictionary<string, SystemRun>> Latest(ISqlRead sql, string[] hosts, CancellationToken ct) =>
        (await sql.QueryAsync($"select distinct on (host_id) {Columns} from system_updates where host_id = any($1) order by host_id, started_at desc", Map, ct, (object)hosts))
            .ToDictionary(r => r.HostId, StringComparer.Ordinal);

    public static async ValueTask<IReadOnlyList<SystemRun>> OpenRuns(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync($"select {Columns} from system_updates where state = 'running' order by started_at", Map, ct);

    public static async Task Progress(SqlTx tx, Guid id, int done, int total, CancellationToken ct) =>
        await tx.ExecAsync("update system_updates set done = $2, total = $3 where id = $1 and state = 'running' and (done <> $2 or total <> $3)", ct, id, done, total);

    /// <summary>Ends an open row; an ended one stays as it is.</summary>
    public static async Task Finish(SqlTx tx, Guid id, string state, string code, bool restart, int done, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update system_updates set state = $2, code = $3, restart = $4, done = $5, ended_at = $6 where id = $1 and state = 'running'", ct, id, state, code, restart, done, now.ToUniversalTime());
}
