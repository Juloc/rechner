using Base.Ui;

namespace Rechner.Updates;

/// <summary>What the first key of the page says now, inside the region that reads itself again: the page's script (<c>UpdatesPage.js</c>) copies it to the key, which stands outside the region.</summary>
public static class PillData
{
    private static readonly Attr DataPill = Attr.Data("pill"), DataRun = Attr.Data("run");

    public static void Write(ref Html h, string label, bool running)
    {
        h.Use("p/UpdatesPage.js");      // the detail page follows its head with the same script
        h.Open(Tag.Span); h.Set(DataPill, label); if (running) h.Set(DataRun, "1"); h.Flag(Attr.Hidden); h.Close(Tag.Span);
    }
}
