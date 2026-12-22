using Base.Ui;

namespace Rechner.Updates;

/// <summary>What the first key of the page says now, inside the region that reads itself again: the page's script (<c>UpdatesPage.js</c>) copies it to the key, which stands outside the region.</summary>
public static class PillData
{
    private static readonly Attr DataPill = Attr.Data("pill");

    public static void Write(ref Html h, string label)
    {
        h.Open(Tag.Span); h.Set(DataPill, label); h.Flag(Attr.Hidden); h.Close(Tag.Span);
    }
}
