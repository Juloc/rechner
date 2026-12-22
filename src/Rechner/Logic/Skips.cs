using Base.Data;
using Npgsql;

namespace Rechner.Updates;

/// <summary>The statements of the table <c>update_skips</c>. Every one names the person (DATA-03).</summary>
public static class Skips
{
    private const string Select = "select item_id, version, skipped_at from update_skips where user_id = $1";

    private static Skip Map(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2));

    public static async ValueTask<IReadOnlyList<Skip>> Of(ISqlRead sql, Guid user, CancellationToken ct) => await sql.QueryAsync(Select, Map, ct, user);

    /// <summary>The same as a part of a batch: it travels with the page's other statement.</summary>
    public static SqlBatch.Rows<Skip> Of(SqlBatch batch, Guid user) => batch.Add(Select, Map, user);

    public static async Task Put(SqlTx tx, Guid user, string item, string version, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("insert into update_skips (user_id, item_id, version, skipped_at) values ($1, $2, $3, $4) on conflict (user_id, item_id) do update set version = excluded.version, skipped_at = excluded.skipped_at",
            ct, user, item, version, now.ToUniversalTime());

    public static async Task<int> Remove(SqlTx tx, Guid user, IReadOnlyList<string> items, CancellationToken ct) =>
        await tx.ExecAsync("delete from update_skips where user_id = $1 and item_id = any($2)", ct, user, items.ToArray());
}
