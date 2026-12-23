using System.Globalization;
using Base.Ui;
using Base.Web;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// The content of the updates page that changes while something runs (the owner's design of 22 December): the facts as large tags, a notice when apps and agents cannot be read, one list per machine (JulOS and the apps on the machine that runs them,
/// its system packages, its agent), a card per machine that is up to date, the skipped ones apart, the line about the safety net and what was updated lately. The words are made while it is written, in the person's language. Built from the base's parts only.
/// </summary>
public sealed class BoardView(UpdateBoard board, bool canUpdate) : IComponent
{
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string DetailHref(string id) => "/updates/" + id;

    public void Write(ref Html h)
    {
        var w = new Words(h.Texts);
        h.Open(Tag.Div); h.Class("stack"u8);
        WriteFacts(ref h, w);
        PillData.Write(ref h, canUpdate ? PillLabel(w) : "", board.Rows.Any(r => r.State == UpdateStates.Running));
        if (board.Source != UpdateProblem.None) SourceNotice(board.Source).Write(ref h);
        foreach (var group in board.Groups)
        {
            var rows = new List<UpdateRow>();
            foreach (var r in group.Rows) rows.Add(Row(ref h, w, r));
            new UpdateList(rows)
            {
                Title = group.Machine ?? w["upd.apps"], Subtitle = group.Machine is null ? w["upd.apps_sub"] : Subtitle(w, group.Os, group.Docker, group.RefreshDenied), Symbol = group.Machine is null ? "grid" : "monitor",
            }.Write(ref h);
        }
        WriteQuiet(ref h, w);
        WriteSkipped(ref h, w);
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

    private void WriteFacts(ref Html h, Words w)
    {
        var hero = BoardRules.HeroOf(board);
        new UpdateFacts
        {
            Security = hero?.Security ?? 0, Restart = hero?.Restart ?? 0, PutBack = board.Rows.Count(r => r.State == UpdateStates.PutBack), Done = hero?.State == UpdateHeroState.Done,
            Checked = board.CheckedAt is { } at ? Looked(ref h, w, at) : null,
        }.Write(ref h);
    }

    // "Gesucht heute um 01:30"; another day in the family's one way
    private static string Looked(ref Html h, Words w, DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, h.Context.Zone);
        return local.Date == TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).Date
            ? w.With("upd.checked_today", ("time", local.ToString("HH:mm", CultureInfo.InvariantCulture)))
            : w.With("upd.why_checked", ("time", h.StampText(at)));
    }

    /// <summary>The words of the first key while the page stands: how far the run is, else how many "Update all" starts; empty when neither.</summary>
    public string PillLabel(Words w)
    {
        if (board.Rows.Any(r => r.State == UpdateStates.Running)) return w.With("upd.running_pct", ("n", N(Percent)));
        return Startable > 0 ? w.With("upd.all", ("n", N(Startable))) : "";
    }

    /// <summary>"Update all" leaves the system packages out: they are installed per machine, after their own question; the skipped ones are not among the rows.</summary>
    public int Startable => board.Rows.Count(r => r.Kind != BoardRow.System && BoardRules.CanStart(r));

    public int Percent => BoardRules.HeroOf(board)?.Percent ?? 0;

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

    /// <summary>The name a row shows: the system packages by their system ("Debian-System", "Windows"), the agent by the app's own words, everything else by its name.</summary>
    public static string DisplayName(Words w, string kind, string name) => kind switch
    {
        BoardRow.System when name == "Windows" => name,
        BoardRow.System => name.Length > 0 ? w.With("upd.system_of", ("os", name)) : w["upd.system"],
        UpdateStates.Agent => w["upd.agent"],
        _ => name,
    };

    // a system row's name is the system's family (BoardRules.OsName)
    private static string Name(Words w, BoardRow r) => DisplayName(w, r.Kind, r.Name);

    public static string Symbol(string kind) => kind switch { BoardRow.System => "monitor", UpdateStates.Julos => "monitor", UpdateStates.Agent => "cpu", _ => "grid" };

    /// <summary>The family picture of an update, when the base embeds one for it.</summary>
    public static string? Picture(string id) => BoardRules.PictureId(id) is { } picture ? AppPictures.Href(picture) : null;

    /// <summary>"14 packages"; what waits on Windows is an update, not a package.</summary>
    public static string Packages(Words w, BoardRow r) =>
        w.With((r.Name == "Windows" ? "upd.n_updates" : "upd.n_packages") + (r.Packages == 1 ? "_one" : ""), ("n", N(r.Packages)));

    private UpdateRow Row(ref Html h, Words w, BoardRow r)
    {
        // a running one without a readable job shows no meter: it only says that it runs
        var state = r.State switch
        {
            UpdateStates.Running => r.Job is null ? UpdateRowState.Ready : UpdateRowState.Running,
            UpdateStates.Done => UpdateRowState.Done,
            UpdateStates.PutBack or UpdateStates.Failed => UpdateRowState.Failed,
            _ => UpdateRowState.Ready,
        };
        var packages = r.Kind == BoardRow.System ? Packages(w, r) : null;
        var from = packages ?? r.From;
        var to = packages is null ? r.To : null;
        if (r.State == UpdateStates.Running && r.Job is null) from = (to is null ? from : from + " " + to) + " \u00b7 " + w["upd.running"];
        if (r.State == UpdateStates.Running && r.Job is null) to = null;
        if (r.State == UpdateStates.Unknown) from += " \u00b7 " + w[r.Job is null ? "upd.sys_checking" : "upd.unknown_short"];      // the base row has no badge for it
        var progress = r.Job is { } job ? BoardRules.ProgressOf(job) : default;
        // the keys keep their room while the row runs or is done (the base hides them there)
        var held = r.State is UpdateStates.Running or UpdateStates.Done;
        var update = canUpdate && (BoardRules.CanStart(r) || (held && (r.Startable || r.Kind == BoardRow.System)));
        var skip = canUpdate && r.Mark.Length > 0 && !r.Broken && (held || SkipRules.CanSkip(r));
        var title = Name(w, r) + " " + (r.To ?? "");
        return new UpdateRow(Name(w, r), DetailHref(r.Id))
        {
            Id = r.Id, State = state, From = from, To = to, SizeBytes = r.State == UpdateStates.Unknown ? null : r.SizeBytes, Symbol = Symbol(r.Kind), ImageHref = Picture(r.Id), Security = r.Security && state != UpdateRowState.Done, Restart = r.Restart,
            Step = progress.Step, StepPercent = progress.StepPercent, Percent = progress.Percent,
            Now = state is UpdateRowState.Running or UpdateRowState.Failed ? BoardRules.Now(w, r) : null,
            Note = state == UpdateRowState.Done ? w.With("upd.runs", ("to", r.To ?? "")) : null,
            ActionAddress = update ? "/updates" : null,
            ActionFields = update ? [("id", r.Id)] : [],
            SkipAddress = skip ? "/updates" : null,
            SkipFields = skip ? [("skip", r.Id), ("mark", r.Mark)] : [],
            Notes = NotesView.Of(ref h, w, r, title.Trim()),
        };
    }

    // the skipped ones in a group of their own; a security update keeps its tag there
    private void WriteSkipped(ref Html h, Words w)
    {
        if (board.Skipped is not { Count: > 0 } skipped) return;
        var rows = new List<UpdateRow>(skipped.Count);
        foreach (var r in skipped)
        {
            var system = r.Kind == BoardRow.System;
            rows.Add(new UpdateRow(Name(w, r), DetailHref(r.Id))
            {
                Id = r.Id, Undo = true, From = system ? Packages(w, r) : null, To = system ? null : r.To, Symbol = Symbol(r.Kind), ImageHref = Picture(r.Id), Security = r.Security, Restart = r.Restart,
                SkipAddress = canUpdate ? "/updates" : null,
                SkipFields = canUpdate ? [("unskip", r.Id)] : [],
                Notes = NotesView.Of(ref h, w, r, (Name(w, r) + " " + (r.To ?? "")).Trim()),
            });
        }
        new UpdateList(rows) { Title = w["upd.skipped"], Subtitle = w["upd.skipped_sub"], Symbol = "skip-next" }.Write(ref h);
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
