using System.Globalization;
using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// The content of the updates page that changes while something runs: the head, a notice when apps and agents cannot be read, one list per machine (the apps and JulOS first), and the machines with nothing as quiet lines.
/// The words are made while it is written, in the person's language. Built from the base's parts only.
/// </summary>
public sealed class BoardView(UpdateBoard board, bool canUpdate) : IComponent
{
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string DetailHref(string id) => "/updates/" + id;

    public void Write(ref Html h)
    {
        var w = new Words(h.Texts);
        h.Open(Tag.Div); h.Class("stack"u8);
        WriteHero(ref h, w);
        if (board.Source != UpdateProblem.None) SourceNotice(board.Source).Write(ref h);
        foreach (var group in board.Groups)
        {
            var rows = new List<UpdateRow>();
            foreach (var r in group.Rows) rows.Add(Row(w, r));
            new UpdateList(rows)
            {
                Title = group.Machine ?? w["upd.apps"], Subtitle = group.Machine is null ? w["upd.apps_sub"] : Subtitle(ref h, w, group), Symbol = group.Machine is null ? "grid" : "monitor",
            }.Write(ref h);
        }
        WriteQuiet(ref h, w);
        if (board.Rows.Any(r => r.State == UpdateStates.Running)) new NoScriptRefresh(5).Write(ref h);
        h.Close(Tag.Div);
    }

    // the system of a machine, the age of its package lists and, beside it, that it does not let Rechner refresh them
    private static string? Subtitle(ref Html h, Words w, BoardGroup group)
    {
        var text = group.ListsCheckedAt is { } read ? group.Os + " \u00b7 " + w.With("upd.lists_checked", ("time", h.StampText(read))) : group.Os;
        return group.RefreshDenied ? text + " \u00b7 " + w["upd.refresh_denied"] : text;
    }

    public static Notice SourceNotice(UpdateProblem problem) => problem == UpdateProblem.NoRight
        ? Notice.Info(new Say("upd.noright"), new LinkButton("/settings/connections", "problem.action_connection", ButtonKind.Quiet) { IconName = "globe" })
        : Notice.Warn("upd.away_text");

    private void WriteHero(ref Html h, Words w)
    {
        if (BoardRules.HeroOf(board) is not { } hero) return;
        var why = new List<string>();
        if (hero.Security > 0) why.Add(w.With(hero.Security == 1 ? "upd.why_security_one" : "upd.why_security", ("n", N(hero.Security))));
        if (hero.Restart > 0) why.Add(w.With(hero.Restart == 1 ? "upd.why_restart_one" : "upd.why_restart", ("n", N(hero.Restart))));
        if (board.CheckedAt is { } at) why.Add(w.With("upd.why_checked", ("time", h.StampText(at))));
        new UpdateHero(hero.State, hero.Count)
        {
            Why = why.Count > 0 ? string.Join(" \u00b7 ", why) : null,
            Percent = hero.Percent,
            Now = hero.Running is { } r ? Name(w, r) + ": " + BoardRules.Now(w, r) : null,
        }.Write(ref h);
    }

    private static string Name(Words w, BoardRow r) => r.Kind == BoardRow.System ? w["upd.system"] : r.Name;

    public static string Symbol(string kind) => kind switch { UpdateStates.App => "grid", UpdateStates.Julos => "monitor", UpdateStates.Agent => "plug", _ => "download" };

    private UpdateRow Row(Words w, BoardRow r)
    {
        // a running one without a readable job shows no meter: it only says that it runs
        var state = r.State switch
        {
            UpdateStates.Running => r.Job is null ? UpdateRowState.Ready : UpdateRowState.Running,
            UpdateStates.Done => UpdateRowState.Done,
            UpdateStates.PutBack or UpdateStates.Failed => UpdateRowState.Failed,
            _ => UpdateRowState.Ready,
        };
        var to = r.Kind == BoardRow.System ? w.With(r.Packages == 1 ? "upd.n_packages_one" : "upd.n_packages", ("n", N(r.Packages))) : r.To;
        if (r.Kind != BoardRow.System && r.State == UpdateStates.Ready && !r.Startable) to += " \u00b7 " + w["upd.no_button"];
        if (r.State == UpdateStates.Running && r.Job is null) to += " \u00b7 " + w["upd.running"];
        var progress = r.Job is { } job ? BoardRules.ProgressOf(job) : default;
        var button = canUpdate && BoardRules.CanStart(r);
        return new UpdateRow(Name(w, r), DetailHref(r.Id))
        {
            Id = r.Id, State = state, From = r.From, To = to, SizeBytes = r.SizeBytes, Symbol = Symbol(r.Kind), Security = r.Security && state != UpdateRowState.Done, Restart = r.Restart,
            Step = progress.Step, StepPercent = progress.StepPercent, Percent = progress.Percent,
            Now = state is UpdateRowState.Running or UpdateRowState.Failed ? BoardRules.Now(w, r) : null,
            Note = state == UpdateRowState.Done ? w.With("upd.runs", ("to", r.To ?? "")) : null,
            ActionAddress = button ? "/updates" : null,
            ActionFields = button ? [("id", r.Id)] : [],
        };
    }

    private void WriteQuiet(ref Html h, Words w)
    {
        foreach (var q in board.Quiet.Where(q => q.RefreshDenied))
        {
            h.Open(Tag.P); h.Class("muted"u8); h.Text(q.Name + " \u00b7 " + w["upd.refresh_denied"]); h.Close(Tag.P);
        }
        // a machine with old package lists is never called up to date
        var fine = new List<string>();
        foreach (var q in board.Quiet.Where(q => q.Problem == HostProblem.None && !q.Off && !q.ListsOld))
            fine.Add(q.ListsCheckedAt is { } at ? q.Name + " (" + w.With("upd.lists_checked", ("time", h.StampText(at))) + ")" : q.Name);
        if (fine.Count > 0) { h.Open(Tag.P); h.Class("muted"u8); h.Text(w.With("upd.up_to_date", ("names", string.Join(", ", fine)))); h.Close(Tag.P); }
        foreach (var q in board.Quiet.Where(q => q.ListsOld && !q.Off))
            Notice.Warn(new Text(q.Name + " \u00b7 " + OldLists(ref h, w, q.ListsCheckedAt))).Write(ref h);
        foreach (var q in board.Quiet.Where(q => q.Problem != HostProblem.None || q.Off))
        {
            h.Open(Tag.P); h.Class("muted"u8);
            h.Text(q.Name + " \u00b7 " + w[q.Problem != HostProblem.None ? "upd.m_" + ProblemView.Word(q.Problem) : "upd.m_off"]);
            h.Close(Tag.P);
        }
    }

    public static string OldLists(ref Html h, Words w, DateTimeOffset? checkedAt) =>
        checkedAt is { } at ? w.With("upd.lists_old", ("time", h.StampText(at))) : w["upd.lists_unknown"];
}
