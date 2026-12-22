using System.Text.Json;
using Base.Data;
using Npgsql;

namespace Rechner.Updates;

/// <summary>The statements of the table <c>system_updates</c>. A caller names only machines of the person's own list (DATA-03, docs/DECISIONS.md); the worker reads every open row.</summary>
public static class SystemUpdates
{
    private const string Columns = "id, host_id, sub, started_by, started_at, ended_at, packages::text, done, total, state, code, restart, confirmed, held";

    private static SystemRun Map(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
        JsonSerializer.Deserialize<List<RunPackage>>(r.GetString(6)) ?? [], r.GetInt32(7), r.GetInt32(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.GetBoolean(11), r.GetBoolean(12), r.GetInt32(13));

    /// <summary>Writes a new open row; false when the machine already has one (the database decides).</summary>
    public static async Task<bool> Open(SqlTx tx, SystemRun run, CancellationToken ct) =>
        await tx.ExecAsync(
            "insert into system_updates (id, host_id, sub, started_by, started_at, packages, total, restart) values ($1, $2, $3, $4, $5, $6::jsonb, $7, $8) on conflict (host_id) where state = 'running' do nothing",
            ct, run.Id, run.HostId, run.Sub, run.StartedBy, run.StartedAt.ToUniversalTime(), JsonSerializer.Serialize(run.Packages), run.Total, run.Restart) == 1;

    /// <summary>The newest install of each of these machines (at most one per machine).</summary>
    public static async ValueTask<IReadOnlyDictionary<string, SystemRun>> Latest(ISqlRead sql, string[] hosts, CancellationToken ct) =>
        (await sql.QueryAsync($"select distinct on (host_id) {Columns} from system_updates where host_id = any($1) order by host_id, started_at desc", Map, ct, (object)hosts))
            .ToDictionary(r => r.HostId, StringComparer.Ordinal);

    /// <summary>The installs of these machines that worked, newest first.</summary>
    public static async ValueTask<IReadOnlyList<SystemRun>> Done(ISqlRead sql, string[] hosts, int max, CancellationToken ct) =>
        await sql.QueryAsync($"select {Columns} from system_updates where host_id = any($1) and state = 'done' and total > 0 and ended_at is not null order by ended_at desc limit $2", Map, ct, hosts, max);

    public static async ValueTask<IReadOnlyList<SystemRun>> OpenRuns(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync($"select {Columns} from system_updates where state = 'running' order by started_at", Map, ct);

    /// <summary>The machines' newest runs that ended after <paramref name="since"/> with an outcome nobody knows.</summary>
    public static async ValueTask<IReadOnlyList<SystemRun>> Unknown(ISqlRead sql, DateTimeOffset since, CancellationToken ct) =>
        await sql.QueryAsync($"select * from (select distinct on (host_id) {Columns} from system_updates order by host_id, started_at desc) newest where state = 'unknown' and ended_at > $1", Map, ct, since.ToUniversalTime());

    /// <summary>A later reading showed that an unknown run got through.</summary>
    public static async Task Resolve(SqlTx tx, Guid id, bool restart, int held, CancellationToken ct) =>
        await tx.ExecAsync("update system_updates set state = 'done', code = 'ok', done = total, restart = $2, held = $3 where id = $1 and state = 'unknown'", ct, id, restart, held);

    /// <summary>The agent lists the job: its count, and from now on a job it no longer knows is lost, not unstarted.</summary>
    public static async Task Progress(SqlTx tx, Guid id, int done, int total, CancellationToken ct) =>
        await tx.ExecAsync("update system_updates set done = $2, total = $3, confirmed = true where id = $1 and state = 'running' and (done <> $2 or total <> $3 or not confirmed)", ct, id, done, total);

    public static async Task Confirm(SqlTx tx, Guid id, CancellationToken ct) =>
        await tx.ExecAsync("update system_updates set confirmed = true where id = $1", ct, id);

    /// <summary>Takes back the row of an order that started nothing: the result before it stays the newest.</summary>
    public static async Task Remove(SqlTx tx, Guid id, CancellationToken ct) =>
        await tx.ExecAsync("delete from system_updates where id = $1 and state = 'running'", ct, id);

    /// <summary>Ends an open row; an ended one stays as it is.</summary>
    public static async Task Finish(SqlTx tx, Guid id, string state, string code, bool restart, int done, DateTimeOffset now, CancellationToken ct, int held = 0) =>
        await tx.ExecAsync("update system_updates set state = $2, code = $3, restart = $4, done = $5, ended_at = $6, held = $7 where id = $1 and state = 'running'", ct, id, state, code, restart, done, now.ToUniversalTime(), held);
}
