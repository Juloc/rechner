using System.Globalization;
using Base.Ui;

namespace Rechner.Updates;

/// <summary>The head of the page of one update: the base's <see cref="UpdateHead"/> with the words of this row. The ring is a dash before a start; its small line is one short word (ready, the step that runs, done).</summary>
public sealed class HeadCard(BoardRow row) : IComponent
{
    public void Write(ref Html h)
    {
        var w = new Words(h.Texts);
        var system = row.Kind == BoardRow.System;
        var percent = row.Job is { } job && row.State != UpdateStates.Unknown ? BoardRules.ProgressOf(job).Percent : (int?)null;
        new UpdateHead(BoardView.DisplayName(w, row.Kind, row.Name), system ? w.With(row.Packages == 1 ? "upd.n_packages_one" : "upd.n_packages", ("n", row.Packages.ToString(CultureInfo.InvariantCulture))) : row.To ?? "")
        {
            From = system ? null : row.From,
            Where = row.Machine.Length > 0 ? row.Machine : w["upd.apps_place"],
            Symbol = BoardView.Symbol(row.Kind), ImageHref = BoardView.Picture(row.Id), Security = row.Security, Restart = row.Restart,
            Percent = percent,
            RingState = row.Job?.Outcome switch { null or RunStates.Unknown => "", UpdateStates.Done => "ok", _ => "danger" },
            RingText = TimeLeft(w, h.Context.Now) ?? w["updring." + BoardRules.RingWord(row)],
        }.Write(ref h);
        PillData.Write(ref h, row.State == UpdateStates.Running ? w.With("upd.running_pct", ("n", (percent ?? 0).ToString(CultureInfo.InvariantCulture))) : "");
    }

    // "0:18 left", only when the door says how long the update takes and that is not over
    private string? TimeLeft(Words w, DateTimeOffset now)
    {
        if (row is not { State: UpdateStates.Running, Seconds: > 0 and var seconds, Job: { Outcome: null } job } || job.Steps.Count == 0 || job.Steps[0].StartedAt is not { } started) return null;
        var left = seconds - (int)(now - started).TotalSeconds;
        return left <= 0 ? null : w.With("upd.left", ("time", (left / 60).ToString(CultureInfo.InvariantCulture) + ":" + (left % 60).ToString("00", CultureInfo.InvariantCulture)));
    }
}
