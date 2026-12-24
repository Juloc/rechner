using System.Globalization;
using Base.Ui;
using Base.Web;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// The content of the updates page that changes while something runs (the owner's design of 22 December): the facts as large tags, a notice when apps and agents cannot be read, one list per machine (JulOS and the apps on the machine that runs them,
/// its system packages, its agent), a card per machine that is up to date, the skipped ones apart, the line about the safety net and what was updated lately. The words are made while it is written, in the person's language. Built from the base's parts only.
/// </summary>
public sealed class BoardView(UpdateBoard board, bool canUpdate, bool part = false, bool canAct = false) : IComponent
{
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string DetailHref(string id) => "/updates/" + id;

    /// <summary>The part of the list page a press exchanges: everything below the head.</summary>
    public const string BoardPart = "upd-board";
    private static readonly string[] Parts = [BoardPart];

    // the place a key posts from, so without script the page comes back there ("g2": the third machine, "ga": the apps of no machine, "gs": the skipped)
    private string Anchor(string? machine)
    {
        var at = -1;
        for (var i = 0; i < board.Machines.All.Count; i++) if (board.Machines.All[i].Name == machine) { at = i; break; }
        return at < 0 ? "ga" : "g" + N(at);
    }

    public void Write(ref Html h)
    {
        var w = new Words(h.Texts);
        h.Open(Tag.Div); h.Class("stack"u8);
        WriteFacts(ref h, w);
        // the name of a restart row opens its question like the key does (UpdatesPage.js)
        h.Use("p/UpdatesPage.js");
        // the restart rows: the offer only for who may restart
        var restarts = new Dictionary<string, RestartRow>(StringComparer.Ordinal);
        foreach (var r in board.Restarts ?? []) if (r.Plain ? canAct : canUpdate || r.Stage != RestartStage.Need) restarts.TryAdd(r.Machine, r);
        var reboot = BoardRules.Rebooting(board.Machines.All);
        if (board.Source != UpdateProblem.None) SourceNotice(board.Source, board.Store).Write(ref h);
        var groups = Groups(restarts);
        foreach (var group in groups)
        {
            var rows = new List<UpdateRow>();
            var restart = group.Machine is null ? null : restarts.GetValueOrDefault(group.Machine);
            if (restart is not null) rows.Add(RestartRowOf(w, restart));
            // the row of "only a new kernel waits" gives way to the restart row
            foreach (var r in group.Rows)
                if (restart is null || !(r.Kind == BoardRow.System && r.KernelWaits && r.Why == SystemRunRules.AllKept)) rows.Add(Row(ref h, w, r, Anchor(group.Machine)));
            var restarting = restart?.Stage == RestartStage.Running;
            Open(ref h, Anchor(group.Machine));
            new UpdateList(rows)
            {
                SwapParts = Parts,
                Title = group.Machine ?? w["upd.apps"], Symbol = group.Machine is null ? "grid" : "monitor",
                Subtitle = group.Machine is null ? w["upd.apps_sub"] : Subtitle(ref h, w, group, reboot.Contains(group.Machine) && !restarting && (group.Off || group.Problem != HostProblem.None)),
                // a machine that restarts is not "off"
                Tag = group.Machine is null || restarting ? null : GroupTag(w, group.Off, group.Problem, reboot.Contains(group.Machine)) ?? SkippedTag(w, group),
            }.Write(ref h);
            h.Close(Tag.Div);
        }
        WriteQuiet(ref h, w, reboot, groups);
        WriteSkipped(ref h, w);
        if (board.Groups.Count > 0) new UpdateNote(w["upd.note"]).Write(ref h);
        WriteHistory(ref h, w);
        // only for the page without script: in the part it would end up in a page with script, which then reloads on its own
        if (!part && (board.Rows.Any(r => r.State == UpdateStates.Running) || board.Restarting)) new NoScriptRefresh(5).Write(ref h);
        h.Close(Tag.Div);
    }

    // the machines with updates, and for a restart row a machine that has none, in the order of the list
    private List<BoardGroup> Groups(IReadOnlyDictionary<string, RestartRow> restarts)
    {
        var groups = board.Groups.ToList();
        var order = board.Machines.All.Select(m => m.Name).ToList();
        foreach (var q in board.Quiet.Where(q => restarts.ContainsKey(q.Name) && groups.All(g => g.Machine != q.Name)))
        {
            var group = new BoardGroup(q.Name, q.Os, [], q.ListsCheckedAt, q.RefreshDenied, q.Docker, q.ListsOld, q.Problem, q.Off);
            var at = groups.FindIndex(g => g.Machine is not null && order.IndexOf(g.Machine) > order.IndexOf(q.Name));
            groups.Insert(at < 0 ? groups.Count : at, group);
        }
        return groups;
    }

    // the one row of a restart, in the words and states of the agreed look; its name leads to the question while one is offered. Its key is a job key in the place of the row's own (the row stays no update)
    private UpdateRow RestartRowOf(Words w, RestartRow r)
    {
        var id = "restart:" + r.HostId;
        var back = w.With("upd.restart_back", ("name", r.Machine));
        switch (r.Stage)
        {
            case RestartStage.Running:
                return new UpdateRow(w["upd.restart_running"], "/updates")
                {
                    Id = id, State = UpdateRowState.Running, Symbol = "power", Percent = r.Percent, Step = Math.Min(4, r.Percent / 20), StepPercent = r.Percent % 20 * 5,
                    Key = OwnKey(null), Do = RestartKey(r, JobKeyState.Running(r.Percent)), Now = r.Name is null ? w[r.Word == "upd.restart_w_one" ? "upd.restart_w_apps" : r.Word!] : w.With(r.Word!, ("name", r.Name)),
                };
            case RestartStage.Done:
                var line = r.NotChecked ? w["upd.restart_not_checked"] : r.Name is null ? w["upd.restart_all"] : w.With(r.Repaired ? "upd.restart_runs_again" : "upd.restart_healed", ("name", r.Name));
                return new UpdateRow(back, "/updates") { Id = id, State = UpdateRowState.Done, Symbol = "check-circle", Note = line, NoBadge = true, Key = OwnKey(null), Do = RestartKey(r, JobKeyState.Done()) };      // the key's place keeps its width to the end
            case RestartStage.NotOk:
                var what = r.Count == 1 ? w.With("upd.restart_broken", ("name", r.Name!)) : w.With("upd.restart_broken_n", ("n", N(r.Count)));
                JobKey? fix = !canUpdate ? null : new JobKey("/updates", "upd.restart_fix")
                {
                    Id = "go-" + id, IconName = "check", Kind = ButtonKind.Outline, Parts = Parts,
                    Fields = r.Fixable ? [("fix", r.HostId)] : [], State = r.Fixable ? JobKeyState.Ready : JobKeyState.RolledBack("upd.short_failed"),
                };
                return new UpdateRow(what, "/updates") { Id = id, State = UpdateRowState.Failed, Symbol = "power", From = w["upd.restart_gone"], Key = new("upd.restart_fix", "check"), Do = fix };
            case RestartStage.Failed:
                var offered = r.Offered && canUpdate;
                return new UpdateRow(w["upd.restart_failed"], r.Offered ? RestartPage.Address(r.HostId) : "/updates")
                {
                    Id = id, State = UpdateRowState.Failed, Symbol = "power", From = r.Reason is null ? null : w[r.Reason], Key = OwnKey(offered ? r : null),
                    Do = offered ? RestartKey(r, JobKeyState.Ready) : !canUpdate ? null : new JobKey("/updates", "updaterow.go") { Id = "go-" + id, Kind = ButtonKind.Outline, Parts = Parts, State = JobKeyState.RolledBack("upd.short_failed") },
                };
            default:
                // the same words as the first page's need
                return new UpdateRow(w[r.Waits ? "need.kernel.title" : "need.restart.title"], Ask(r))
                {
                    Id = id, Symbol = "power", From = w[r.Waits ? "need.kernel.line" : r.Kernel ? "need.restart.kernel" : "need.restart.line"], Key = OwnKey(r), Do = RestartKey(r, JobKeyState.Ready),
                };
        }
    }

    // what the row is (no update, its own words); the key that stands there is RestartKey
    private static UpdateRowKey OwnKey(RestartRow? r) => new("upd.restart_go", "power", r is null ? null : Ask(r));

    private static string Ask(RestartRow r) => r.Plain ? "/machines/" + Uri.EscapeDataString(r.HostId) + "/restart?from=updates" : RestartPage.Address(r.HostId);

    // the key that asks first and then shows the restart; the same shape in every state, so it takes over the next one in place
    private JobKey? RestartKey(RestartRow r, JobKeyState state) => !(r.Plain ? canAct : canUpdate) ? null : new JobKey("/updates", "upd.restart_go")
    {
        Id = "go-restart:" + r.HostId, IconName = "power", Kind = ButtonKind.Outline, Parts = Parts, Question = Ask(r), State = state,
    };

    // the key of an update's row in every state; null for who may only look. A row with no key today but a reason has it locked; a system one asks first
    private JobKey? KeyOf(Words w, BoardRow r, string at)
    {
        if (!canUpdate) return null;
        var state = r.State switch
        {
            UpdateStates.Running => BoardRules.RunningState(r),
            UpdateStates.Done => JobKeyState.Done(),
            UpdateStates.PutBack => r.Startable ? JobKeyState.Failed("upd.short_put_back") : JobKeyState.RolledBack("upd.short_put_back"),
            UpdateStates.Failed => BoardRules.CanTry(r) ? JobKeyState.Failed("upd.short_failed") : JobKeyState.RolledBack("upd.short_failed"),
            UpdateStates.Unknown => JobKeyState.Locked(r.Job is null ? "upd.sys_checking" : "upd.unknown_short"),
            _ => r.Startable ? JobKeyState.Ready : JobKeyState.Locked(WhyKey(w, r)),
        };
        return new JobKey("/updates", "updaterow.go")
        {
            Id = "go-" + r.Id, Kind = ButtonKind.Outline, PhoneRound = true, Parts = Parts, State = state,
            Fields = state.Name == "locked" ? [] : [("id", r.Id), ("at", at)],
            Question = r.Kind == BoardRow.System ? SystemInstallPage.Address(r.Id) : null,
        };
    }

    private static void Open(ref Html h, string anchor)
    {
        h.Open(Tag.Div); h.Set(Attr.Id, anchor);
    }

    // why it cannot be asked, when the tag "no answer" does not say it already
    private static bool Untold(HostProblem problem) => problem is not (HostProblem.None or HostProblem.Unreadable);

    // nothing of this machine waits any more, but something is put aside: it says so instead of "up to date"
    private Badge? SkippedTag(Words w, BoardGroup group)
    {
        if (group.Rows.Any(r => r.State != UpdateStates.Done) || board.Skipped is not { Count: > 0 } skipped) return null;
        var apps = group.Rows.Any(r => r.Kind is UpdateStates.App or UpdateStates.Julos);
        var n = skipped.Count(r => r.Kind is UpdateStates.App or UpdateStates.Julos ? apps : r.Machine == group.Machine);
        return n > 0 ? Badge.OfText(w.With("upd.tag_skipped", ("n", N(n))), BadgeKind.No) : null;
    }

    // the one tag in the head of a machine: that it cannot be asked comes first, else that it needs a restart
    private static Badge? GroupTag(Words w, bool off, HostProblem problem, bool restart)
    {
        if (off) return Badge.OfText(w["upd.tag_off"], BadgeKind.No);
        if (problem != HostProblem.None) return Badge.OfText(w["upd.tag_silent"], BadgeKind.No);
        return restart ? RestartTag(w) : null;
    }

    private static Badge RestartTag(Words w) => new("upd.tag_restart", BadgeKind.Info) { IconName = "power" };

    // the system of a machine ("Debian 13 · Docker"), and everything else its head has to say in words: a restart the tag has no room for, lists that are old, why it cannot be asked, that it does not let Rechner refresh
    private static string? Subtitle(ref Html h, Words w, BoardGroup g, bool restart)
    {
        var parts = new List<string>();
        if (g.Os is { Length: > 0 } os) parts.Add(os);
        if (g.Docker) parts.Add(w["upd.docker"]);
        if (restart) parts.Add(w["upd.tag_restart"]);
        if (g.ListsOld) parts.Add(Old(ref h, w, g.ListsCheckedAt));
        if (Untold(g.Problem)) parts.Add(w["upd.m_" + ProblemView.Word(g.Problem)]);
        if (g.RefreshDenied) parts.Add(w.For(g.Os, "upd.refresh_denied"));
        return parts.Count > 0 ? string.Join(" \u00b7 ", parts) : null;
    }

    // "list is 9 days old"
    public static string Old(ref Html h, Words w, DateTimeOffset? checkedAt)
    {
        if (checkedAt is not { } at) return w["upd.old_unknown"];
        var days = Math.Max(1, (int)(h.Context.Now - at).TotalDays);
        return w.With(days == 1 ? "upd.old_day" : "upd.old_days", ("n", N(days)));
    }

    private void WriteFacts(ref Html h, Words w)
    {
        var hero = BoardRules.HeroOf(board);
        new UpdateFacts
        {
            Security = hero?.Security ?? 0, Restart = hero?.Restart ?? BoardRules.Restarts(board), PutBack = board.Rows.Count(r => r.State == UpdateStates.PutBack), Done = hero?.State == UpdateHeroState.Done,
            Checked = board.CheckedAt is { } at ? Looked(ref h, w, at) : null,
            // while something runs and for an hour after, the row of the tags keeps its room: the first tag that appears moves nothing
            KeepRoom = BoardRules.Lately(board, h.Context.Now),
        }.Write(ref h);
    }

    // "Last looked today at 01:30", "... yesterday at 02:30", else with the date
    private static string Looked(ref Html h, Words w, DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, h.Context.Zone);
        var days = DaysAgo(ref h, local);
        var time = ("time", local.ToString("HH:mm", CultureInfo.InvariantCulture));
        return days == 0 ? w.With("upd.checked_today", time) : days == 1 ? w.With("upd.checked_yesterday", time) : w.With("upd.why_checked", ("date", Date(ref h, local)), time);
    }

    private static int DaysAgo(ref Html h, DateTimeOffset local) => (TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).Date - local.Date).Days;

    // "20 Dec" (German "20. Dez.")
    private static string Date(ref Html h, DateTimeOffset local)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Axis(b, DateOnly.FromDateTime(local.DateTime), h.Texts.Format)]);
    }

    /// <summary>A moment as these pages write it: "today, 04:12", "yesterday, 04:12", "20 Dec, 04:05".</summary>
    public static string Day(ref Html h, Words w, DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, h.Context.Zone);
        var days = DaysAgo(ref h, local);
        var time = ("time", local.ToString("HH:mm", CultureInfo.InvariantCulture));
        return days == 0 ? w.With("upd.day_today", time) : days == 1 ? w.With("upd.day_yesterday", time) : w.With("upd.day", ("date", Date(ref h, local)), time);
    }

    private void WriteHistory(ref Html h, Words w)
    {
        if (board.History is not { Count: > 0 } past) return;
        var rows = new List<UpdatePast>(past.Count);
        foreach (var p in past)
            rows.Add(new UpdatePast(DisplayName(w, p.Kind, p.Name), p.Version, (p.Machine.Length > 0 ? p.Machine + " \u00b7 " : "") + Day(ref h, w, p.At), p.PutBack) { ImageHref = Picture(p.Id), Symbol = Symbol(p.Kind) });
        new UpdateHistory(rows).Write(ref h);
    }

    private const int LongVersions = 16;

    public static Notice SourceNotice(UpdateProblem problem, string? store = null) => problem == UpdateProblem.NoRight
        ? Notice.Info(new Say("upd.noright"), store is null ? new LinkButton("/settings/connections", "problem.action_connection", ButtonKind.Quiet) { IconName = "globe" }
            : new LinkButton(store, "upd.open_store", ButtonKind.Quiet) { IconName = "external", NewTab = true })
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

    // why a waiting row cannot be started (a text key)
    private static string WhyKey(Words w, BoardRow r)
    {
        var code = r.Why;
        // an install that worked a moment ago says so first; what is left is mostly a new kernel
        if (code == SystemRunRules.AllKept)
            return r.Job is { Outcome: UpdateStates.Done } ? r.KernelWaits ? "upd.done_kernel_waits" : "upd.done_rest_waits" : r.KernelWaits ? "upd.kernel_waits" : "upd.rest_waits";
        return code == "lists_old" ? "upd.short_search_first" : w.Has("upd.why_not." + code) ? "upd.why_not." + code : "upd.why_not.other";
    }

    private UpdateRow Row(ref Html h, Words w, BoardRow r, string at)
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
        var putBack = r.State == UpdateStates.PutBack;
        var skip = canUpdate && r.Mark.Length > 0 && !r.Broken && (held || SkipRules.CanSkip(r));
        var title = Name(w, r) + " " + (r.To ?? "");
        var size = r.State == UpdateStates.Unknown ? null : r.SizeBytes;
        string? why = null;
        if (canUpdate && !r.Startable && r.State == UpdateStates.Ready)
        {
            (from, to, size) = (w[WhyKey(w, r)], null, null);
            why = from;
        }
        return new UpdateRow(Name(w, r), DetailHref(r.Id))
        {
            Id = r.Id, State = state, PutBack = putBack, From = from, To = to, SizeBytes = size, Symbol = Symbol(r.Kind), ImageHref = Picture(r.Id), Security = r.Security && state != UpdateRowState.Done, Restart = r.Restart,
            Step = progress.Step, StepPercent = progress.StepPercent, Percent = progress.Percent,
            // a put back row's badge says "put back": its line is the reason alone
            Now = putBack ? BoardRules.Code(w, r.Job?.Code) : state is UpdateRowState.Running or UpdateRowState.Failed ? BoardRules.Now(w, r) : null,
            // a narrow list has room for a word only: the reason and the counts stand on the detail page
            NowShort = why is not null ? why : state switch
            {
                UpdateRowState.Running => BoardRules.StepTitle(w, progress.Step),
                UpdateRowState.Failed when !r.Broken => w[putBack ? "upd.short_put_back" : "upd.short_failed"],
                // two long versions do not fit beside the keys: the new one whole instead of a cut one
                UpdateRowState.Ready when from is not null && to is not null && from.Length + to.Length > LongVersions => "\u2192 " + to,
                _ => null,
            },
            Note = state == UpdateRowState.Done ? w.With("upd.runs", ("to", r.To ?? "")) : null,
            Do = KeyOf(w, r, at),
            SkipAddress = skip ? "/updates" : null,
            SkipFields = skip ? [("skip", r.Id), ("mark", r.Mark), ("at", at)] : [],
            Notes = NotesView.Of(ref h, w, r, title.Trim()),
        };
    }

    // the skipped ones in a group of their own; a security update keeps its tag there
    private void WriteSkipped(ref Html h, Words w)
    {
        if (board.Skipped is not { Count: > 0 } skipped) return;
        var rows = new List<UpdateRow>(skipped.Count);
        var apps = board.Groups.FirstOrDefault(g => g.Rows.Any(r => r.Kind is UpdateStates.App or UpdateStates.Julos));
        var appsAt = Anchor(apps?.Machine ?? BoardRules.DockerMachine(board.Machines.All)?.Name);
        foreach (var r in skipped)
        {
            var system = r.Kind == BoardRow.System;
            // the second line of an agent and of system packages names the machine
            var named = system || r.Kind == UpdateStates.Agent;
            var what = system ? Packages(w, r) : r.To;
            rows.Add(new UpdateRow(Name(w, r), DetailHref(r.Id))
            {
                Id = r.Id, Undo = true, From = named ? r.Machine + " \u00b7 " + what : null, To = named ? null : r.To, Symbol = Symbol(r.Kind), ImageHref = Picture(r.Id), Security = r.Security, Restart = r.Restart,
                SkipAddress = canUpdate ? "/updates" : null,
                SkipFields = canUpdate ? [("unskip", r.Id), ("at", system || r.Kind == UpdateStates.Agent ? Anchor(r.Machine) : appsAt)] : [],
                Notes = NotesView.Of(ref h, w, r, (Name(w, r) + " " + (r.To ?? "")).Trim()),
            });
        }
        Open(ref h, "gs");
        new UpdateList(rows) { SwapParts = Parts, Title = w["upd.skipped"], Subtitle = w["upd.skipped_sub"], Symbol = "x" }.Write(ref h);
        h.Close(Tag.Div);
    }

    // a machine with nothing to update: the quiet card, "up to date", or with the tag that says why that cannot be said (off, no answer, a restart, only skipped ones, old lists)
    private void WriteQuiet(ref Html h, Words w, IReadOnlySet<string> reboot, IReadOnlyList<BoardGroup> groups)
    {
        var shown = groups.Select(g => g.Machine).ToHashSet(StringComparer.Ordinal);
        foreach (var q in board.Quiet.Where(q => !shown.Contains(q.Name)))
        {
            var restart = reboot.Contains(q.Name);
            var tag = GroupTag(w, q.Off, q.Problem, restart);
            var skipped = q.Skipped > 0 ? w.With("upd.tag_skipped", ("n", N(q.Skipped))) : null;
            tag ??= skipped is not null ? Badge.OfText(skipped, BadgeKind.No) : q.ListsOld ? Badge.OfText(Old(ref h, w, q.ListsCheckedAt), BadgeKind.No) : null;
            // what the tag does not say stands in the second line
            var group = new BoardGroup(q.Name, q.Os, [], q.ListsCheckedAt, q.RefreshDenied, q.Docker, q.ListsOld && (q.Off || q.Problem != HostProblem.None || restart || q.Skipped > 0), q.Problem, q.Off);
            var words = Subtitle(ref h, w, group, restart && (q.Off || q.Problem != HostProblem.None));
            if (skipped is not null && (q.Off || q.Problem != HostProblem.None || restart)) words = (words is null ? "" : words + " \u00b7 ") + skipped;
            Open(ref h, Anchor(q.Name));
            new UpdateList([]) { Title = q.Name, Subtitle = words, Symbol = "monitor", Current = true, Tag = tag }.Write(ref h);
            h.Close(Tag.Div);
        }
    }

}
