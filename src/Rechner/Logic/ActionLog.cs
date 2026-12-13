using Base.Data;

namespace Rechner.Hosts;

/// <summary>
/// What writes and reads the table <c>actions</c> (SVC-01: a method takes a transaction or a scope and never opens one). A row belongs to the person who pressed the button: every statement names <c>owner_id</c> (DATA-03, DATA-01: values travel as parameters).
/// </summary>
public static class ActionLog
{
    public const string Ok = "ok";
    public const int Keep = 200;

    private const string Columns = "id, host_id, host_name, kind, target, started, result";

    /// <summary>Writes one line for the person; the history keeps the last <see cref="Keep"/> lines of each person (older ones go in the same transaction).</summary>
    public static async ValueTask Write(SqlTx tx, Guid owner, string hostId, string hostName, ActionKind kind, string target, DateTimeOffset started, string result, CancellationToken ct)
    {
        await tx.ExecAsync("insert into actions (owner_id, host_id, host_name, kind, target, started, result) values ($1, $2, $3, $4, $5, $6, $7)", ct,
            owner, hostId, hostName, ActionKinds.Word(kind), target, started.UtcDateTime, result);
        await tx.ExecAsync("delete from actions where owner_id = $1 and id in (select id from actions where owner_id = $1 order by started desc, id desc offset $2)", ct, owner, Keep);
    }

    /// <summary>The last lines of the person's own history, the newest first.</summary>
    public static async ValueTask<IReadOnlyList<ActionRow>> Recent(SqlScope sql, Guid owner, int limit, CancellationToken ct) =>
        await sql.QueryAsync($"select {Columns} from actions where owner_id = $1 order by started desc, id desc limit $2", Read, ct, owner, limit);

    private static ActionRow Read(Npgsql.NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), ActionKinds.Parse(r.GetString(3)) ?? ActionKind.Reboot, r.GetString(4), r.Time(5).ToUniversalTime(), r.GetString(6));
}
