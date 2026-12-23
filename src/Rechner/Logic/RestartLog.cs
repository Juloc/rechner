using Base.Data;
using Npgsql;

namespace Rechner.Updates;

/// <summary>The statements of the table <c>restarts</c>. A caller names only machines of the person's own list (DATA-03, docs/DECISIONS.md); the worker reads every open row.</summary>
public static class RestartLog
{
    private const string Columns = "id, host_id, sub, started_by, started_at, ended_at, state, code";

    private static RestartRun Map(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7));

    /// <summary>Writes a new open row; false when the machine already has one (the database decides).</summary>
    public static async Task<bool> Open(SqlTx tx, RestartRun run, CancellationToken ct) =>
        await tx.ExecAsync("insert into restarts (id, host_id, sub, started_by, started_at) values ($1, $2, $3, $4, $5) on conflict (host_id) where state = 'running' do nothing",
            ct, run.Id, run.HostId, run.Sub, run.StartedBy, run.StartedAt.ToUniversalTime()) == 1;

    /// <summary>A partial restart runs again ("Fix"): false when it is not partial any more.</summary>
    public static async Task<bool> Reopen(SqlTx tx, Guid id, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update restarts set state = 'running', code = 'repair', started_at = $2, ended_at = null where id = $1 and state = 'partial'", ct, id, now.ToUniversalTime()) == 1;

    public static async Task Finish(SqlTx tx, Guid id, string state, string code, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update restarts set state = $2, code = $3, ended_at = $4 where id = $1 and state = 'running'", ct, id, state, code, now.ToUniversalTime());

    /// <summary>An order the agent did not take because another job runs: as if never asked for.</summary>
    public static async Task Remove(SqlTx tx, Guid id, CancellationToken ct) => await tx.ExecAsync("delete from restarts where id = $1 and state = 'running'", ct, id);

    private const string LatestSql = $"select distinct on (host_id) {Columns} from restarts where host_id = any($1) order by host_id, started_at desc";

    /// <summary>The newest restart of each of these machines (at most one per machine).</summary>
    public static async ValueTask<IReadOnlyDictionary<string, RestartRun>> Latest(ISqlRead sql, string[] hosts, CancellationToken ct) =>
        (await sql.QueryAsync(LatestSql, Map, ct, (object)hosts)).ToDictionary(r => r.HostId, StringComparer.Ordinal);

    /// <summary>The same, as a part of a batch.</summary>
    public static SqlBatch.Rows<RestartRun> Latest(SqlBatch batch, string[] hosts) => batch.Add(LatestSql, Map, (object)hosts);

    public static async ValueTask<IReadOnlyList<RestartRun>> OpenRuns(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync($"select {Columns} from restarts where state = 'running' order by started_at", Map, ct);

    /// <summary>Whether a restart this person ordered runs: the list keeps its row while it cannot be read.</summary>
    public static async ValueTask<bool> RunsFor(ISqlRead sql, Guid user, CancellationToken ct) =>
        (await sql.QueryAsync("select 1 from restarts where state = 'running' and started_by = $1 limit 1", r => 1, ct, user)).Count > 0;
}
