using Base.Data;
using Npgsql;

namespace Rechner.Hosts;

/// <summary>The statements of <c>need_later</c> (always one person's) and <c>disk_days</c> (the machine's).</summary>
public static class NeedStore
{
    private const string LaterSql = "select need_id, level, value, until from need_later where user_id = $1 and until > $2";

    public static SqlBatch.Rows<LaterMark> Later(SqlBatch batch, Guid user, DateTimeOffset now) =>
        batch.Add(LaterSql, r => new LaterMark(r.GetString(0), (NeedLevel)r.GetInt16(1), r.GetDouble(2), r.GetFieldValue<DateTimeOffset>(3)), user, now.ToUniversalTime());

    public static async Task Put(SqlTx tx, Guid user, LaterMark mark, DateTimeOffset now, CancellationToken ct)
    {
        await tx.ExecAsync("delete from need_later where user_id = $1 and until <= $2", ct, user, now.ToUniversalTime());
        await tx.ExecAsync("insert into need_later (user_id, need_id, level, value, until) values ($1, $2, $3, $4, $5) on conflict (user_id, need_id) do update set level = excluded.level, value = excluded.value, until = excluded.until",
            ct, user, mark.NeedId, (short)mark.Level, mark.Value, mark.Until.ToUniversalTime());
    }

    public static async Task Remove(SqlTx tx, Guid user, string needId, CancellationToken ct) =>
        await tx.ExecAsync("delete from need_later where user_id = $1 and need_id = $2", ct, user, needId);

    public static async Task WriteDay(SqlTx tx, string host, DateOnly day, DiskUse disk, CancellationToken ct) =>
        await tx.ExecAsync("insert into disk_days (host_id, mount, day, used_gb, total_gb) values ($1, $2, $3, $4, $5) on conflict (host_id, mount, day) do update set used_gb = excluded.used_gb, total_gb = excluded.total_gb",
            ct, host, disk.Mount, day, disk.UsedGb, disk.TotalGb);

    public static async Task<int> Forget(SqlTx tx, DateOnly before, CancellationToken ct) => await tx.ExecAsync("delete from disk_days where day < $1", ct, before);
}
