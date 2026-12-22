using System.Globalization;
using Base.Ui;
using Base.Web;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// The content of the updates page that changes while something runs: the head, a notice when apps and agents cannot be read, one list per machine (JulOS and the apps on the machine that runs them, its system packages, its agent), a card per machine that is up to date,
/// the line about the safety net and what was updated lately. The words are made while it is written, in the person's language. Built from the base's parts only.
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
                Title = group.Machine ?? w["upd.apps"], Subtitle = group.Machine is null ? w["upd.apps_sub"] : Subtitle(w, group.Os, group.Docker, group.RefreshDenied), Symbol = group.Machine is null ? "grid" : "monitor",
            }.Write(ref h);
        }
        WriteQuiet(ref h, w);
        if (board.Groups.Count > 0) new UpdateNote(w["upd.note"]).Write(ref h);
        WriteHistory(ref h, w);
        if (board.Rows.Any(r => r.State == UpdateStates.Running)) new NoScriptRefresh(5).Write(ref h);
        h.Close(Tag.Div);
    }

    // the system of a machine ("Debian 13 · Docker"), and that it does not let Rechner refresh its lists
    private static string? Subtitle(Words w, string? os, bool docker, bool refreshDenied)
    {
        var parts = new List<string>();
        if (os is { Length: > 0 }) parts.Add(os);
        if (docker) parts.Add(w["upd.docker"]);
        if (refreshDenied) parts.Add(w["upd.refresh_denied"]);
        return parts.Count > 0 ? string.Join(" \u00b7 ", parts) : null;
    }

    private void WriteHistory(ref Html h, Words w)
    {
        if (board.History is not { Count: > 0 } past) return;
        var rows = new List<UpdatePast>(past.Count);
        foreach (var p in past)
            rows.Add(new UpdatePast(DisplayName(w, p.Kind, p.Name), p.Version, h.StampText(p.At), p.PutBack) { ImageHref = Picture(p.Id), Symbol = Symbol(p.Kind) });
        new UpdateHistory(rows).Write(ref h);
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
            ImageHref = AppPictures.Href("hosts"),
            Why = why.Count > 0 ? string.Join(" \u00b7 ", why) : null,
            Percent = hero.Percent,
            Now = hero.Running is { } r ? Name(w, r) + ": " + BoardRules.Now(w, r) : null,
        }.Write(ref h);
    }

    /// <summary>The name a row shows: the system packages by their system ("Debian-System"), the agent by the app's own words, everything else by its name.</summary>
    public static string DisplayName(Words w, string kind, string name) => kind switch
    {
        BoardRow.System => name.Length > 0 ? w.With("upd.system_of", ("os", name)) : w["upd.system"],
        UpdateStates.Agent => w["upd.agent"],
        _ => name,
    };

    // a system row's name is the system's family (BoardRules.OsName)
    private static string Name(Words w, BoardRow r) => DisplayName(w, r.Kind, r.Name);

    public static string Symbol(string kind) => kind switch { BoardRow.System => "monitor", UpdateStates.Julos => "monitor", UpdateStates.Agent => "cpu", _ => "grid" };

    /// <summary>The family picture of an update, when the base embeds one for it.</summary>
    public static string? Picture(string id) => BoardRules.PictureId(id) is { } picture ? AppPictures.Href(picture) : null;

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
        var packages = r.Kind == BoardRow.System ? w.With(r.Packages == 1 ? "upd.n_packages_one" : "upd.n_packages", ("n", N(r.Packages))) : null;
        var from = packages ?? r.From;
        var to = packages is null ? r.To : null;
        if (r.State == UpdateStates.Running && r.Job is null) from = (to is null ? from : from + " " + to) + " \u00b7 " + w["upd.running"];
        if (r.State == UpdateStates.Running && r.Job is null) to = null;
        if (r.State == UpdateStates.Unknown) from += " \u00b7 " + w[r.Job is null ? "upd.sys_checking" : "upd.unknown_short"];      // the base row has no badge for it
        var progress = r.Job is { } job ? BoardRules.ProgressOf(job) : default;
        var button = canUpdate && BoardRules.CanStart(r);
        return new UpdateRow(Name(w, r), DetailHref(r.Id))
        {
            Id = r.Id, State = state, From = from, To = to, SizeBytes = r.State == UpdateStates.Unknown ? null : r.SizeBytes, Symbol = Symbol(r.Kind), ImageHref = Picture(r.Id), Security = r.Security && state != UpdateRowState.Done, Restart = r.Restart,
            Step = progress.Step, StepPercent = progress.StepPercent, Percent = progress.Percent,
            Now = state is UpdateRowState.Running or UpdateRowState.Failed ? BoardRules.Now(w, r) : null,
            Note = state == UpdateRowState.Done ? w.With("upd.runs", ("to", r.To ?? "")) : null,
            ActionAddress = button ? "/updates" : null,
            ActionFields = button ? [("id", r.Id)] : [],
        };
    }

    private void WriteQuiet(ref Html h, Words w)
    {
        // up to date: it answered, it is on and its lists are not old (a machine with old lists is never called so)
        foreach (var q in board.Quiet.Where(BoardRules.IsCurrent))
            new UpdateList([]) { Title = q.Name, Subtitle = Subtitle(w, q.Os, q.Docker, q.RefreshDenied), Symbol = "monitor", Current = true }.Write(ref h);
        foreach (var q in board.Quiet.Where(q => q.ListsOld && !q.Off))
        {
            Notice.Warn(new Text(q.Name + " \u00b7 " + OldLists(ref h, w, q.ListsCheckedAt))).Write(ref h);
            if (q.RefreshDenied) new Muted(new Text(q.Name + " \u00b7 " + w["upd.refresh_denied"])).Write(ref h);
        }
        foreach (var q in board.Quiet.Where(q => q.Problem != HostProblem.None || q.Off))
        {
            new Muted(new Text(q.Name + " \u00b7 " + w[q.Problem != HostProblem.None ? "upd.m_" + ProblemView.Word(q.Problem) : "upd.m_off"])).Write(ref h);
        }
    }

    public static string OldLists(ref Html h, Words w, DateTimeOffset? checkedAt) =>
        checkedAt is { } at ? w.With("upd.lists_old", ("time", h.StampText(at))) : w["upd.lists_unknown"];
}
