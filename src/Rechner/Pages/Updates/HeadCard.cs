using System.Globalization;
using Base.Ui;

namespace Rechner.Updates;

/// <summary>The head of the page of one update: its picture (a symbol), from and to, the machine, the tags and, for an update with steps, the ring of its progress (empty before a start: nothing is shown that JulOS did not give).</summary>
public sealed class HeadCard(BoardRow row, bool ring = true) : IComponent
{
    public void Write(ref Html h)
    {
        var w = new Words(h.Texts);
        var n = row.Packages.ToString(CultureInfo.InvariantCulture);
        var versions = row.Kind == BoardRow.System ? w.With(row.Packages == 1 ? "upd.n_packages_one" : "upd.n_packages", ("n", n))
            : (row.From is { } from ? from + " \u2192 " : "") + row.To;
        var tags = new List<IComponent>();
        if (row.Security) tags.Add(Badge.Gone("updaterow.tag_security"));
        if (row.Restart) tags.Add(Badge.Neutral("updaterow.tag_restart"));
        if (ring) tags.Add(Ring(w));
        new Card(null, new RowList([ListRow.Of(BoardView.Symbol(row.Kind), "", new Text(versions), new Text(row.Kind == UpdateStates.App ? w["upd.apps_place"] : row.Machine), null, false, null, tags)])).Write(ref h);
    }

    private Ring Ring(Words w)
    {
        if (row.Job is not { } job)
            return new Ring(0, 100) { Text = "\u2013", Label = w[row.State == UpdateStates.Running ? "upd.running" : row.Startable ? "updres.ready" : "upd.no_button"] };
        var p = BoardRules.ProgressOf(job);
        var text = p.Percent.ToString(CultureInfo.InvariantCulture) + " %";
        return new Ring(p.Percent, 100) { Text = text, Label = text, State = job.Outcome == UpdateStates.Done ? "ok" : job.Outcome is null ? "" : "danger" };
    }
}
