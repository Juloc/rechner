using Base.Ui;

namespace Rechner.Updates;

/// <summary>What the first key of the page says now, inside the region that reads itself again: the page's script (<c>UpdatesPage.js</c>) copies it to the key, which stands outside the region.</summary>
public static class PillData
{
    private static readonly Attr DataPill = Attr.Data("pill"), DataRun = Attr.Data("run"), DataEnd = Attr.Data("end");

    /// <param name="ended">Set for a page that must not read itself again when the run ends (the system packages: nothing on it may move): what the first key says then.</param>
    public static void Write(ref Html h, string label, bool running, string? ended = null)
    {
        h.Use("p/UpdatesPage.js");      // the detail page follows its head with the same script
        h.Open(Tag.Span); h.Set(DataPill, label); if (running) h.Set(DataRun, "1"); if (ended is not null) h.Set(DataEnd, ended); h.Flag(Attr.Hidden); h.Close(Tag.Span);
    }
}
