using Base.Data;

namespace Rechner.Hosts;

/// <summary>
/// What writes the table <c>samples</c> (SVC-01: a method takes a transaction and never opens one). The rows belong to the installation's machines, not to a person (DATA-03, docs/DECISIONS.md), so no statement names an owner.
/// </summary>
public static class SampleLog
{
    private const string Columns = "host_id, minute, step, cpu, mem, disk_read, disk_write, net_in, net_out, temp, minutes";

    /// <summary>Writes rows (a row of a machine and minute that exists is replaced). One statement for all of them.</summary>
    public static async ValueTask Write(SqlTx tx, IReadOnlyList<Sample> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        await tx.ExecAsync($"""
            insert into samples ({Columns})
            select * from unnest($1::text[], $2::timestamptz[], $3::smallint[], $4::float8[], $5::float8[], $6::float8[], $7::float8[], $8::float8[], $9::float8[], $10::float8[], $11::smallint[])
            on conflict (host_id, minute) do update set step = excluded.step, cpu = excluded.cpu, mem = excluded.mem, disk_read = excluded.disk_read, disk_write = excluded.disk_write,
                net_in = excluded.net_in, net_out = excluded.net_out, temp = excluded.temp, minutes = excluded.minutes
            """, ct,
            rows.Select(r => r.HostId).ToArray(), rows.Select(r => r.Minute.UtcDateTime).ToArray(), rows.Select(r => (short)r.Step).ToArray(),
            rows.Select(r => r.Cpu).ToArray(), rows.Select(r => r.Mem).ToArray(), rows.Select(r => r.DiskRead).ToArray(), rows.Select(r => r.DiskWrite).ToArray(),
            rows.Select(r => r.NetIn).ToArray(), rows.Select(r => r.NetOut).ToArray(), rows.Select(r => r.Temp).ToArray(), rows.Select(r => (short)SampleMath.Covered(r)).ToArray());
    }

    /// <summary>
    /// Folds the minute rows older than 24 hours into 5-minute rows and deletes what is older than 7 days; both in the transaction the caller holds, so a fold is all or nothing.
    /// Returns how many minute rows were folded and how many rows were deleted.
    /// </summary>
    public static async ValueTask<(int Folded, int Deleted)> Maintain(SqlTx tx, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = SampleMath.FoldCutoff(now).UtcDateTime;
        var old = await tx.QueryAsync($"select {Columns} from samples where step = 1 and minute < $1 order by minute", Read, ct, cutoff);
        if (old.Count > 0)
        {
            // a minute row that comes late into a bucket that is folded already (a restart, a write that was waiting) joins the row that is there, weighted by minutes, and does not replace it
            var starts = old.Select(r => SampleMath.FloorTo(r.Minute, SampleMath.FoldMinutes).UtcDateTime).Distinct().ToArray();
            var folded = await tx.QueryAsync($"select {Columns} from samples where step = {SampleMath.FoldMinutes} and minute = any($1::timestamptz[])", Read, ct, (object)starts);
            await Write(tx, SampleMath.Bucket([.. old, .. folded], SampleMath.FoldMinutes), ct);
            await tx.ExecAsync("delete from samples where step = 1 and minute < $1", ct, cutoff);
        }
        var deleted = await tx.ExecAsync("delete from samples where minute < $1", ct, SampleMath.DeleteCutoff(now).UtcDateTime);
        return (old.Count, deleted);
    }

    public static Sample Read(Npgsql.NpgsqlDataReader r) =>
        new(r.GetString(0), r.Time(1).ToUniversalTime(), r.GetInt16(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8), r.IsDBNull(9) ? null : r.GetDouble(9), r.GetInt16(10));

    /// <summary>The columns of <see cref="Read"/>, for a read service's own statement.</summary>
    public const string ReadColumns = Columns;
}
