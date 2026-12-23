using System.Text.Json;
using Base.Data;
using Npgsql;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>The statements of the table <c>system_updates</c>. A caller names only machines of the person's own list (DATA-03, docs/DECISIONS.md); the worker reads every open row.</summary>
public static class SystemUpdates
{
    private const string Columns = "id, host_id, sub, started_by, started_at, ended_at, packages::text, done, total, state, code, restart, confirmed, held, seen, seen_at, over, idle_since";

    private static SystemRun Map(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
        JsonSerializer.Deserialize<List<RunPackage>>(r.GetString(6)) ?? [], r.GetInt32(7), r.GetInt32(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.GetBoolean(11), r.GetBoolean(12), r.GetInt32(13),
        r.IsDBNull(14) ? null : r.GetString(14), r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15), r.GetBoolean(16), r.IsDBNull(17) ? null : r.GetFieldValue<DateTimeOffset>(17));

    /// <summary>Writes a new open row; false when the machine already has one (the database decides).</summary>
    public static async Task<bool> Open(SqlTx tx, SystemRun run, CancellationToken ct) =>
        await tx.ExecAsync(
            "insert into system_updates (id, host_id, sub, started_by, started_at, packages, total, restart) values ($1, $2, $3, $4, $5, $6::jsonb, $7, $8) on conflict (host_id) where state = 'running' do nothing",
            ct, run.Id, run.HostId, run.Sub, run.StartedBy, run.StartedAt.ToUniversalTime(), JsonSerializer.Serialize(run.Packages), run.Total, run.Restart) == 1;

    /// <summary>Notes what the reading said about each package of a run (kind, size, source): only the packages of the run, at the version it installs.</summary>
    public static async Task Describe(SqlTx tx, SystemRun run, IReadOnlyList<PackageUpdate> read, CancellationToken ct)
    {
        var noted = run.Packages.Select(p => read.FirstOrDefault(x => x.Name == p.Name && x.New == p.To) is { } x ? p with { Kind = x.Kind, SizeKb = x.SizeKb, Source = x.Source, Kernel = x.Kernel } : p).ToList();
        await tx.ExecAsync("update system_updates set packages = $2::jsonb where id = $1", ct, run.Id, JsonSerializer.Serialize(noted));
    }

    private const string DoneSql = $"select {Columns} from system_updates where host_id = any($1) and state = 'done' and total > 0 and ended_at is not null order by ended_at desc limit $2";

    private const string LatestSql = $"select distinct on (host_id) {Columns} from system_updates where host_id = any($1) order by host_id, started_at desc";

    /// <summary>The newest install of each of these machines, as a part of a batch.</summary>
    public static SqlBatch.Rows<SystemRun> Latest(SqlBatch batch, string[] hosts) => batch.Add(LatestSql, Map, (object)hosts);

    /// <summary>The newest install of each of these machines (at most one per machine).</summary>
    public static async ValueTask<IReadOnlyDictionary<string, SystemRun>> Latest(ISqlRead sql, string[] hosts, CancellationToken ct) =>
        (await sql.QueryAsync(LatestSql, Map, ct, (object)hosts))
            .ToDictionary(r => r.HostId, StringComparer.Ordinal);

    /// <summary>The installs of these machines that worked, newest first, as a part of a batch.</summary>
    public static SqlBatch.Rows<SystemRun> Done(SqlBatch batch, string[] hosts, int max) => batch.Add(DoneSql, Map, hosts, max);

    public static async ValueTask<IReadOnlyList<SystemRun>> OpenRuns(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync($"select {Columns} from system_updates where state = 'running' order by started_at", Map, ct);

    /// <summary>The machines' newest runs that a later reading may still change: an outcome nobody can tell, a locked package system, a repair verdict. One that is not shown to be over is read however old it is.</summary>
    public static async ValueTask<IReadOnlyList<SystemRun>> Unsettled(ISqlRead sql, DateTimeOffset since, CancellationToken ct) =>
        await sql.QueryAsync($"select * from (select distinct on (host_id) {Columns} from system_updates order by host_id, started_at desc) newest where (state = 'unknown' or code in ('apt_locked', 'repair')) and state <> 'running' and (not over or ended_at > $1)", Map, ct, since.ToUniversalTime());

    /// <summary>A later reading showed that the run got through.</summary>
    public static async Task Resolve(SqlTx tx, Guid id, bool restart, int held, CancellationToken ct) =>
        await tx.ExecAsync("update system_updates set state = 'done', code = 'ok', done = total, restart = $2, held = $3, over = true where id = $1 and state <> 'running'", ct, id, restart, held);

    /// <summary>What the last reading showed and since when; with it the state and the code the run has now.</summary>
    public static async Task Observe(SqlTx tx, Guid id, string state, string code, string seen, DateTimeOffset since, bool over, DateTimeOffset? idle, CancellationToken ct) =>
        await tx.ExecAsync("update system_updates set state = $2, code = $3, seen = $4, seen_at = $5, over = $6, idle_since = $7 where id = $1 and state <> 'running'", ct, id, state, code, seen, since.ToUniversalTime(), over, idle?.ToUniversalTime());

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
