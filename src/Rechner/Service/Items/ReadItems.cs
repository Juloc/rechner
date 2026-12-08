using Base.Core;
using Base.Service;
using Npgsql;

namespace Rechner.Items;

/// <param name="After">The cursor of the previous page (its <c>next</c>): only entries after it. Null, or a text that is no cursor, is the start of the list.</param>
/// <param name="Limit">How many entries at most; kept between 1 and <see cref="PageRequest.MaxLimit"/>.</param>
/// <param name="Search">Part of a title, or null.</param>
/// <param name="OpenOnly">Only what is not done; null means the person's own setting <c>items.hideDone</c>.</param>
public sealed record ItemsQuery(string? After = null, int Limit = PageRequest.DefaultLimit, string? Search = null, bool? OpenOnly = null);

/// <param name="Due">The day the entry is due, or null (the timeline shows an entry on it).</param>
public sealed record ItemRow(Guid Id, string Title, string Note, bool Done, DateTimeOffset CreatedAt, DateOnly? Due = null);

/// <summary>The page of entries, and whether only the open ones were asked for (what the filter then shows as chosen).</summary>
public sealed record ItemList(Page<ItemRow> Items, bool OpenOnly);

/// <summary>
/// One bounded page of a person's items, newest first, by cursor (LIST-01): the rows after the last one seen, one more than asked, so the page knows whether there is a next one. Never a count.
/// The search is in the title; "open only" is the question of the request or, without one, the person's own setting. All of it is ONE statement, so the page stays at two trips. The statement names
/// the owner (DATA-03).
/// </summary>
[Tool(Main = true)]
public sealed class ReadItems : Service<ItemsQuery, ItemList>
{
    /// <summary>The start of the list: after the largest id there is none.</summary>
    public static readonly Guid Start = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

    public override ServiceInfo Info => new(Op.Read, "items.read");

    // f always has one row (the filter), the join to the entries may find none: then the entry columns are null
    private const string Sql = """
        with f as (select coalesce($5::boolean, (select value = 'true'::jsonb from user_settings where user_id = $1 and key = 'items.hideDone'), false) as open_only)
        select f.open_only, i.id, i.title, i.note, i.done, i.created_at, i.due
        from f left join lateral (
            select id, title, note, done, created_at, due from sk_items
            where user_id = $1 and id < $2 and (not f.open_only or not done) and ($4::text is null or title ilike $4 escape '\')
            order by id desc limit $3) i on true
        order by i.id desc
        """;

    private static (bool OpenOnly, ItemRow? Item) Row(NpgsqlDataReader r) =>
        (r.GetBoolean(0), r.IsDBNull(1) ? null : new ItemRow(r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6)));

    /// <summary>The text between percent signs, with the signs of the pattern itself taken literally.</summary>
    private static string? Pattern(string? search) =>
        string.IsNullOrWhiteSpace(search) ? null : "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    protected override async ValueTask<Result<ItemList>> Run(Call<ItemsQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, PageRequest.MaxLimit);          // a limit is never trusted (LIST-01)
        var after = Cursor.TryDecode(c.In.After, out var id) ? id : Start;
        var rows = await c.Sql.QueryAsync(Sql, Row, c.Ct, c.UserId, after, limit + 1, Pattern(c.In.Search), c.In.OpenOnly);
        var items = new List<ItemRow>(rows.Count);
        foreach (var (_, item) in rows) if (item is not null) items.Add(item);
        return new ItemList(Page<ItemRow>.From(items, limit, r => Cursor.Encode(r.Id)), rows[0].OpenOnly);
    }
}
