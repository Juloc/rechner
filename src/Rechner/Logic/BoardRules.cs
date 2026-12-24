using System.Net;
using System.Text;
using Base.Ui;
using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>Words of the person's language for the rules that make text (the page's writer and the poll door both have a <see cref="TextSet"/>).</summary>
public readonly struct Words(TextSet texts)
{
    /// <summary>The words for a machine: what waits on Windows is an update, never a package, so it has its own words (<c>..._win</c>) where the others say package.</summary>
    public string For(string? system, string key) => this[Key(system, key)];
    public string Key(string? system, string key) => BoardRules.IsWindows(system) && texts.Has(key + "_win") ? key + "_win" : key;

    public string this[string key] => WebUtility.HtmlDecode(Encoding.UTF8.GetString(texts.Get(key)));
    public bool Has(string key) => texts.Has(key);
    public string Or(string key, string fallback) => texts.Has(key) ? this[key] : fallback;

    public string With(string key, params (string Name, string Value)[] values)
    {
        var s = this[key];
        foreach (var (name, value) in values) s = s.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return s;
    }
}

/// <summary>Where a running or failed update stands: the step (0 to 4), how far that step is (0 without a count), the whole (0 to 100) and the counts of the step when the door gives them.</summary>
public readonly record struct Progress(int Step, int StepPercent, int Percent, long? Done, long? Total, string? Unit);

public readonly record struct Hero(UpdateHeroState State, int Count, int Percent, int Security, int Restart, BoardRow? Running);

/// <summary>The rules of the updates page: what groups where, what may be started, what the head says and what a job of the door looks like as steps. Pure, so a test asks them without a server.</summary>
public static class BoardRules
{
    public static readonly string[] StepKeys = ["backup", "download", "install", "restart", "check"];

    public static string SystemId(string hostId) => "system:" + hostId;

    /// <summary>Whether the button is there now: the door has one and the update waits.</summary>
    public static bool CanStart(BoardRow r) => r.Startable && r.State == UpdateStates.Ready;

    /// <summary>The same on the detail page, where a put back or failed update can be tried again.</summary>
    public static bool CanTry(BoardRow r) => r.Startable && r.State is UpdateStates.Ready or UpdateStates.PutBack or UpdateStates.Failed or UpdateStates.Unknown;

    /// <summary>What "Update all" takes. For now the agents alone: an app is started one by one until the docker app says that all of them may go together (an app with a database of its own needs steps in between). Then the apps and JulOS come back here.</summary>
    public static bool InAll(string kind) => kind == UpdateStates.Agent;

    /// <summary>The order of "Update all": every one it takes (<see cref="InAll"/>) that may start now, JulOS itself last (it restarts the centre the others go through).</summary>
    public static IReadOnlyList<UpdateItem> StartOrder(IReadOnlyList<UpdateItem> items) =>
        [.. items.Where(i => InAll(i.Kind) && i.Startable && i.State == UpdateStates.Ready).OrderBy(i => i.Kind == UpdateStates.Julos ? 1 : 0)];

    /// <summary>The state of the key of a row that runs: waiting while every step still waits, else running with its share (a job that cannot be read has no share).</summary>
    public static JobKeyState RunningState(BoardRow r) =>
        r.Job is not { } job ? JobKeyState.Running() : job.Outcome is null && job.Steps.All(s => s.State == UpdateStates.Wait) ? JobKeyState.Waiting : JobKeyState.Running(ProgressOf(job).Percent);

    /// <summary>How long after the end of its last one "Update all" still says how it ended.</summary>
    public static readonly TimeSpan DoneShownFor = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The state of "Update all" in the head, or null when there is no key: running over every row it started ("3 of 7" and the share, ended ones count whole), else over whatever runs; ready while something may start;
    /// after a run of its own done, taken back or failed.
    /// </summary>
    public static JobKeyState? AllState(UpdateBoard board, DateTimeOffset now)
    {
        var rows = board.Rows.ToList();
        var batch = board.Batch;
        var set = batch is null ? [] : rows.Where(r => batch.Started.Contains(r.Id)).ToList();
        if (!set.Any(r => r.State == UpdateStates.Running)) set = rows.Where(r => r.State == UpdateStates.Running).ToList() is { Count: > 0 } running ? running : set;
        if (set.Any(r => r.State == UpdateStates.Running))
        {
            var ended = set.Count(r => r.State != UpdateStates.Running);
            var share = ended + set.Where(r => r.State == UpdateStates.Running).Sum(r => r.Job?.Fraction ?? 0);
            return JobKeyState.Running((int)Math.Round(100 * share / set.Count, MidpointRounding.AwayFromZero), step: ended, of: set.Count);
        }
        var startable = rows.Any(r => InAll(r.Kind) && CanStart(r));
        if (batch is { Refused: > 0 } && startable) return JobKeyState.Failed("upd.short_failed");
        if (startable) return JobKeyState.Ready;
        // a run of its own keeps its key for a moment after its last one ended, so that the page read that follows the end finds it; a page opened later has none
        if (batch is null || (set.Select(r => EndedAt(r.Job)).Max() ?? batch.Ended) is not { } last || now - last > DoneShownFor) return null;
        if (batch.Started.Count == 0 && batch.Refused > 0) return JobKeyState.Failed("upd.short_failed");
        return batch.Refused > 0 || set.Any(r => r.State is UpdateStates.PutBack or UpdateStates.Failed) ? JobKeyState.RolledBack("upd.short_failed") : JobKeyState.Done();
    }

    public static BoardRow Row(UpdateItem i, UpdateJob? job = null) =>
        // the door's restart is the thing updated restarting; the tag stands only where the machine or JulOS itself restarts
        new(i.Id, i.Kind, i.Name, i.Machine, i.From, i.To, i.SizeBytes, i.Security, i.Restart && i.Kind == UpdateStates.Julos, i.State, i.Startable, 0, job, Notes: i.Notes, Seconds: i.Seconds, Mark: i.To, NotesDate: i.NotesDate, Why: i.ByHand ? RunningVersions.NotFromStore : null);

    // the family's pictures the base embeds for this app (Directory.Build.props, BaseAppIcon)
    private static readonly HashSet<string> Pictures =
    [
        "ai", "caddy", "calendar", "cookbook", "docker", "files", "finance", "health", "home", "hosts", "icon-studio", "jularr", "julos", "kata", "life", "mail", "meter", "nas", "pages", "paper", "photos", "piano", "products", "purchases",
        "receipts", "remote", "renovate", "salary", "school", "to-do",
    ];

    /// <summary>The family picture of an update by its id (<c>julos</c>, <c>app:&lt;name&gt;</c>); null for anything else and for an app without one (the grid symbol stands then).</summary>
    public static string? PictureId(string itemId)
    {
        if (itemId == UpdateStates.Julos) return "julos";
        if (!itemId.StartsWith("app:", StringComparison.Ordinal)) return null;
        var name = itemId[4..].ToLowerInvariant() switch { "todo" => "to-do", "school-notes" => "school", "docker-app" => "docker", "rechner" => "hosts", var other => other };
        return Pictures.Contains(name) ? name : null;
    }

    /// <summary>The family of a system from what a machine says about itself ("Debian GNU/Linux 13" -> "Debian", "Microsoft Windows 11" -> "Windows"); empty when it says none.</summary>
    public static string OsName(string? os)
    {
        var word = (os ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => !w.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)) ?? "";
        return word.Length > 1 && word.All(char.IsLetter) ? word : "";
    }

    /// <summary>Whether a system ("Windows", "Windows 11") is Windows.</summary>
    public static bool IsWindows(string? os) => OsName(os) == "Windows";

    /// <summary>The machine the apps and JulOS run on: the one machine of the list that says it runs docker; null when none or several do.</summary>
    public static HostSummary? DockerMachine(IReadOnlyList<HostSummary> hosts) => hosts.Where(h => h.Docker).Take(2).ToList() is [var one] ? one : null;

    /// <summary>Whether a machine may be called up to date: it answered, it is on, and its package lists are not old.</summary>
    public static bool IsCurrent(QuietMachine q) => q.Problem == HostProblem.None && !q.Off && !q.ListsOld;

    private static DateTimeOffset? EndedAt(UpdateJob? job) => job?.Steps.Max(s => s.EndedAt);

    /// <summary>
    /// Whether a finished item of the door is history and no row any more: it ended more than a day ago; a done one in any case, a put back one only when it cannot be tried again.
    /// </summary>
    public static bool IsPast(UpdateItem i, UpdateJob? job, DateTimeOffset now) =>
        (i.State == UpdateStates.Done || i.State == UpdateStates.PutBack && !i.Startable) && EndedAt(job) is { } ended && now - ended > ShowRunFor;

    public const int MaxHistory = 5;

    /// <summary>What was updated lately, newest first: the done and put back items of the door that are no row any more (<see cref="IsPast"/>, with the time their job ended; one that still is a row is not said twice, and nothing under it moves when a run ends) and the installs of system packages that worked. An entry without a time is not listed.</summary>
    public static IReadOnlyList<PastUpdate> History(IReadOnlyList<UpdateItem> items, IReadOnlyDictionary<string, UpdateJob> jobs, IReadOnlyList<SystemRun> runs, IReadOnlyList<HostSummary> hosts, DateTimeOffset now)
    {
        var past = new List<PastUpdate>();
        foreach (var i in items)
            if (IsPast(i, jobs.GetValueOrDefault(i.Id), now) && EndedAt(jobs.GetValueOrDefault(i.Id)) is { } at)
                past.Add(new PastUpdate(i.Id, i.Kind, i.Name, i.To, at, i.State == UpdateStates.PutBack, i.Kind == UpdateStates.Agent ? i.Machine : ""));
        foreach (var r in runs)
            if (r is { State: RunStates.Done, EndedAt: { } ended } && hosts.FirstOrDefault(h => h.Id == r.HostId) is { } host)
                past.Add(new PastUpdate(SystemId(r.HostId), BoardRow.System, OsName(host.Os), null, ended, false, host.Name));
        return [.. past.OrderByDescending(p => p.At).Take(MaxHistory)];
    }

    /// <summary>How long after its end an install is still shown with its steps.</summary>
    public static readonly TimeSpan ShowRunFor = TimeSpan.FromHours(24);

    /// <summary>
    /// The system packages of a machine, with its newest install when that runs or ended within a day. Running while it runs; failed while it did not work or packages are half set up; done when it worked and nothing waits; else ready
    /// (with a button when <see cref="SystemRunRules.Why"/> allows it).
    /// </summary>
    public static BoardRow SystemRow(HostUpdates h, SystemRun? run = null, DateTimeOffset now = default, string os = "")
    {
        if (run is { EndedAt: { } ended } && now - ended > ShowRunFor && !SystemRunRules.MayStillRun(run)) run = null;
        var broken = h.Broken && !h.Unsettled && run?.State != RunStates.Running && !SystemRunRules.MayStillRun(run);
        var state = run?.State switch
        {
            RunStates.Running => UpdateStates.Running,
            // how it ended cannot be told: neither failed nor done
            RunStates.Unknown => UpdateStates.Unknown,
            // half set up, or an install that did not work, is never up to date, with or without packages left to upgrade
            _ when broken => UpdateStates.Failed,
            // half set up, but maybe only for now: neither said to need a repair nor to be up to date
            _ when h.Broken && h.Unsettled && run?.State != RunStates.Running => UpdateStates.Unknown,
            RunStates.Failed => UpdateStates.Failed,
            RunStates.Done when h.Packages.Count == 0 && h.Problem == HostProblem.None => UpdateStates.Done,
            _ => UpdateStates.Ready,
        };
        var running = state == UpdateStates.Running;
        return new(SystemId(h.HostId), BoardRow.System, OsName(os), h.Name, null, null, h.Packages.Sum(p => (long)p.SizeKb) is var kb and > 0 ? kb * 1024 : null, h.Security > 0 || (running || state == UpdateStates.Done) && run!.Packages.Any(p => p.Security), run is null ? h.Kernel : run.Restart, state,
            !running && !SystemRunRules.MayStillRun(run) && SystemRunRules.Why(h) is null, (running || state == UpdateStates.Done) && !run!.IsRepair ? run.Total : h.Packages.Count, run is null ? null : JobOf(run, now), broken, Mark: SkipRules.Mark(h.Packages),
            Why: state == UpdateStates.Ready ? SystemRunRules.Why(h) : null, ListsCheckedAt: h.ListsCheckedAt, KernelWaits: h.Packages.Any(p => p.Kernel && p.Kept));
    }

    /// <summary>The install whose own packages the page of a machine shows: one that runs, or one that worked within a day with nothing new waiting (held back ones aside). A repair has none.</summary>
    public static SystemRun? ShownRun(SystemRun? run, HostUpdates h, DateTimeOffset now) =>
        run is { IsRepair: false } && (run.State == RunStates.Running || run.State == RunStates.Done && h.Packages.All(p => p.Kept) && (run.EndedAt is not { } ended || now - ended <= ShowRunFor)) ? run : null;

    /// <summary>An install as the five steps of a job, so the timeline and the list show it like every other update.</summary>
    public static UpdateJob JobOf(SystemRun run, DateTimeOffset now)
    {
        var done = run.State == RunStates.Done;
        // the agent counts the packages it sets up: none yet is the download, all of them is the services after it
        var at = done ? 5 : run.IsRepair ? 2 : run.Done <= 0 ? 1 : run.Done < run.Total ? 2 : run.State == RunStates.Running ? 3 : 4;
        var here = run.State == RunStates.Running ? UpdateStates.Running : run.State == RunStates.Unknown ? UpdateStates.Wait : UpdateStates.Failed;
        // "a restart is still needed" only at the end of a run that worked and only when the machine says so
        var due = done && run.Restart;
        var lines = run.IsRepair ? RepairLines(due) : SystemLines(due);
        var steps = new List<JobStep>(5);
        for (var i = 0; i < 5; i++)
        {
            var state = i < at ? UpdateStates.Done : i == at ? here : UpdateStates.Wait;
            var half = state is UpdateStates.Running or UpdateStates.Failed;
            // the restart of the machine is the person's to do: the line about it stays open, also when the install is done
            var read = lines[i].Select((key, n) => new JobLine(key, key, key is "sys_reboot" or "sys_noreboot" ? UpdateStates.Wait : half ? n == 0 ? state : UpdateStates.Wait : state)).ToList();
            var counted = i == 2 && run.Total > 0;      // from the start and also when the end cannot be told, so the step never changes its size
            // no step's time is measured; the running one shows how long the install has run
            DateTimeOffset? from = state == UpdateStates.Running ? run.StartedAt : null;
            steps.Add(new JobStep(StepKeys[i], state, read, counted ? state == UpdateStates.Wait ? 0 : Math.Min(run.Done, run.Total) : null, counted ? run.Total : null, counted ? "packages" : null, from, null));
        }
        var fraction = done ? 1 : run.Total > 0 ? Math.Round(0.1 + 0.7 * Math.Min(run.Done, run.Total) / run.Total, 2) : 0.1;
        var outcome = run.State == RunStates.Running ? null : run.State;
        return new UpdateJob(run.Id, SystemId(run.HostId), steps, outcome, run.Code, fraction, run.Held);
    }

    /// <summary>
    /// One group per machine, in this order: JulOS and the apps (on the one machine that runs docker; a group of their own when there is none or several), its system packages, its agent. A machine with nothing is quiet. An agent of a machine that is not in
    /// the list of machines (another person's, which the owner of the centre sees) has a group under the name the door gives. Finished items that are history (<see cref="IsPast"/>) are left out.
    /// </summary>
    public static (IReadOnlyList<BoardGroup> Groups, IReadOnlyList<QuietMachine> Quiet) Group(
        IReadOnlyList<HostSummary> hosts, IReadOnlyList<HostUpdates> packages, IReadOnlyList<UpdateItem> items, IReadOnlyDictionary<string, UpdateJob>? jobs = null,
        IReadOnlyDictionary<string, SystemRun>? runs = null, IReadOnlySet<string>? denied = null, DateTimeOffset now = default)
    {
        UpdateJob? JobOfItem(UpdateItem i) => jobs?.GetValueOrDefault(i.Id);
        BoardRow Of(UpdateItem i) => Row(i, JobOfItem(i));
        var open = items.Where(i => !IsPast(i, JobOfItem(i), now)).ToList();
        var groups = new List<BoardGroup>();
        var quiet = new List<QuietMachine>();
        var apps = open.Where(i => i.Kind != UpdateStates.Agent).OrderBy(i => i.Kind == UpdateStates.Julos ? 0 : 1).Select(Of).ToList();
        var docker = DockerMachine(hosts);
        if (apps.Count > 0 && docker is null) groups.Add(new BoardGroup(null, null, apps));
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in hosts)
        {
            var rows = new List<BoardRow>();
            if (docker is not null && h.Id == docker.Id) rows.AddRange(apps);
            var p = packages.FirstOrDefault(x => x.HostId == h.Id);
            var run = runs?.GetValueOrDefault(h.Id);
            // a running or failed install, and half set up packages, keep their row whatever else the machine answers
            var packaged = SystemRow(p ?? new HostUpdates(h.Id, h.Name, h.State, CopyKind.Unknown, 0, 0, false, []), run, now, h.Os);
            if (p is { Problem: HostProblem.None, Packages.Count: > 0 } || packaged.State is UpdateStates.Running or UpdateStates.Failed or UpdateStates.Unknown) rows.Add(packaged);
            foreach (var r in open.Where(i => i.Kind == UpdateStates.Agent && i.MachineId == h.Id).Select(Of)) { rows.Add(r); placed.Add(r.Id); }
            var refused = denied?.Contains(h.Id) == true;
            var problem = p?.Problem ?? HostProblem.None;
            var old = p is { ListsOld: true, Problem: HostProblem.None };
            if (rows.Count > 0) groups.Add(new BoardGroup(h.Name, h.Os, rows, p?.ListsCheckedAt, refused, h.Docker, old, problem, h.State == HostState.Down));
            // a machine that could not be asked says so, also when its agent or the apps have a row
            if (rows.Count == 0 || problem != HostProblem.None || old) quiet.Add(new QuietMachine(h.Name, problem, h.State == HostState.Down, p?.ListsCheckedAt, old, refused && rows.Count == 0, h.Os, h.Docker));
        }
        foreach (var other in open.Where(i => i.Kind == UpdateStates.Agent && !placed.Contains(i.Id)).GroupBy(i => i.Machine))
            groups.Add(new BoardGroup(other.Key, null, [.. other.Select(Of)]));
        return (groups, quiet);
    }

    /// <summary>The short word in the ring of the head (texts <c>updring.*</c>): the step that runs, how it ended, or whether it waits for a start.</summary>
    public static string RingWord(BoardRow r) => r.State switch
    {
        UpdateStates.Running => r.Job is { Outcome: null } job ? StepKeys[ProgressOf(job).Step] : "running",
        UpdateStates.Done => "done",
        UpdateStates.PutBack => "put_back",
        UpdateStates.Failed => "failed",
        UpdateStates.Unknown => "unknown",
        // it worked; what is left waits for more than this button
        _ when r.Job is { Outcome: UpdateStates.Done } && r.Why == SystemRunRules.AllKept => "done",
        _ => r.Startable ? "ready" : "waits",
    };

    public static Progress ProgressOf(UpdateJob job)
    {
        var at = -1;
        for (var i = 0; i < job.Steps.Count; i++) if (job.Steps[i].State is UpdateStates.Failed or UpdateStates.Running) { at = i; break; }
        if (at < 0) for (var i = 0; i < job.Steps.Count; i++) if (job.Steps[i].State != UpdateStates.Done) { at = i; break; }
        if (at < 0) at = job.Steps.Count - 1;
        var s = job.Steps[at];
        var counted = s is { Done: not null, Total: > 0 };
        return new Progress(at, counted ? (int)Math.Clamp(100 * s.Done!.Value / s.Total!.Value, 0, 100) : 0, (int)Math.Round(job.Fraction * 100, MidpointRounding.AwayFromZero),
            counted ? s.Done : null, counted ? s.Total : null, counted ? s.Unit : null);
    }

    /// <summary>The machines that need a restart of their own (the agent's word), as long as it is true.</summary>
    public static IReadOnlySet<string> Rebooting(IReadOnlyList<HostSummary> hosts) => hosts.Where(h => h.NeedsReboot && !h.Container).Select(h => h.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether something runs, or ran to its end within the last hour.</summary>
    public static bool Lately(UpdateBoard board, DateTimeOffset now) =>
        board.Rows.Any(r => r.State == UpdateStates.Running || EndedAt(r.Job) is { } ended && now - ended < TimeSpan.FromHours(1))
        || board.History?.Any(p => now - p.At < TimeSpan.FromHours(1)) == true;

    /// <summary>How many restarts are there to do: the machines that need one, and the waiting updates that bring one on a machine that does not need one yet.</summary>
    public static int Restarts(UpdateBoard board)
    {
        var machines = Rebooting(board.Machines.All);
        return machines.Count + board.Groups.Where(g => g.Machine is null || !machines.Contains(g.Machine)).Sum(g => g.Rows.Count(r => r.Restart && r.State is UpdateStates.Ready or UpdateStates.Running));
    }

    /// <summary>
    /// The head of the list. Running while an update runs (the count is what is left, the meter the share of the run: ended ones count whole, running ones their fraction); else Ready while something waits; else Failed when some were not updated;
    /// else Done. Null when nothing is known to wait and the apps and agents cannot be read, or a machine's package lists are old (the head must not claim that all is up to date).
    /// </summary>
    public static Hero? HeroOf(UpdateBoard board)
    {
        var rows = board.Rows.ToList();
        var running = rows.Where(r => r.State == UpdateStates.Running).ToList();
        var ready = rows.Where(r => r.State == UpdateStates.Ready && r.Open).ToList();
        var failed = rows.Where(r => r.State is UpdateStates.PutBack or UpdateStates.Failed).ToList();
        var waiting = ready.Concat(running).ToList();
        var security = waiting.Count(r => r.Security);
        var restart = Restarts(board);
        if (running.Count > 0)
        {
            var run = rows.Count(r => r.State != UpdateStates.Ready);      // an unknown one has ended
            var share = rows.Count(r => r.State is UpdateStates.Done or UpdateStates.PutBack or UpdateStates.Failed or UpdateStates.Unknown) + running.Sum(r => r.Job?.Fraction ?? 0);
            return new Hero(UpdateHeroState.Running, waiting.Count, (int)Math.Round(100 * share / run, MidpointRounding.AwayFromZero), security, restart, running[0]);
        }
        // nobody can say that all is done while the end of a run is unknown
        if (waiting.Count == 0 && failed.Count == 0 && rows.Any(r => r.State == UpdateStates.Unknown)) return null;
        if (ready.Count > 0) return new Hero(UpdateHeroState.Ready, ready.Count, 0, security, restart, null);
        if (failed.Count > 0) return new Hero(UpdateHeroState.Failed, failed.Count, 0, 0, restart, null);
        if (board.Source != UpdateProblem.None || board.Quiet.Any(q => q.ListsOld)) return null;
        // "all is up to date" only when nothing waits, nothing is put aside and no machine needs a restart
        return restart == 0 && board.Skipped is not { Count: > 0 } && !rows.Any(r => r.State == UpdateStates.Ready) ? new Hero(UpdateHeroState.Done, 0, 0, 0, 0, null) : new Hero(UpdateHeroState.Ready, 0, 0, 0, restart, null);
    }

    /// <summary>The words of the outcome code; an unknown one is the general word.</summary>
    public static string Code(Words w, string? code) => w.Or("updcode." + code, w["updcode.failed"]);

    public static string StepTitle(Words w, int step) => w["steptimeline.step." + StepKeys[step]];

    /// <summary>"Download · 40 of 72 MB" while running, the reason while failed.</summary>
    public static string Now(Words w, BoardRow row)
    {
        if (row.Broken) return w["upd.sys_broken"];
        if (row.State == UpdateStates.Unknown && row.Job is null) return w["upd.sys_checking"];
        if (row.State == UpdateStates.Unknown) return w.With("upd.unknown", ("reason", Code(w, row.Job?.Code)));
        if (row.State is UpdateStates.PutBack or UpdateStates.Failed)
            return w.With(row.State == UpdateStates.PutBack ? "upd.put_back" : row.Job?.Outcome == RunStates.Unknown ? "upd.unknown" : "upd.failed", ("reason", Code(w, row.Job?.Code)));
        if (row.Job is not { } job) return w["upd.running"];
        var p = ProgressOf(job);
        var title = StepTitle(w, p.Step);
        return p.Total is { } total ? title + " \u00b7 " + w.With("steptimeline.part", ("done", p.Done!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("total", total.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("unit", Unit(w, p.Unit, row.Kind == BoardRow.System ? row.Name : null))).TrimEnd() : title;
    }

    // the unit of a step's count: the door's own word, or one of the app's
    private static string Unit(Words w, string? unit, string? system = null) => unit is null ? "" : w.Or(w.Key(system, "updunit." + unit), unit);

    /// <summary>
    /// The five steps of one update for the timeline, with every line from the start. Without a job (not started, or a job that cannot be read) every step and line waits. Words come from the stable keys of the door, the door's text for a key the app does not know.
    /// </summary>
    public static StepTimelineView Timeline(BoardRow row, UpdateJob? job, Words w, DateTimeOffset now)
    {
        var agent = row.Kind == UpdateStates.Agent;
        var system = row.Kind == BoardRow.System ? row.Name : null;
        var kind = agent ? "agent" : row.Kind != BoardRow.System ? "app" : IsRepair(job) ? "repair" : "system";
        var steps = new List<TimelineStep>();
        for (var i = 0; i < StepKeys.Length; i++)
        {
            var key = StepKeys[i];
            var s = job?.Steps[i];
            var what = w.With(w.Key(system, $"updwhat.{kind}.{key}"), ("from", row.From ?? ""), ("to", row.To ?? ""));
            var lines = s is null
                ? [.. DefaultLines(row)[i].Select(l => new TimelineLine(w.For(system, "updline." + l)))]
                : s.Lines.Select(l => new TimelineLine(w.Or(w.Key(system, "updline." + l.Key), l.Text), l.State is UpdateStates.Done or UpdateStates.Failed ? l.State : UpdateStates.Wait)).ToArray();
            var seconds = s?.StartedAt is { } from ? (int)Math.Clamp(((s.EndedAt ?? now) - from).TotalSeconds, 0, 86_400) : 0;
            TimelineMeter? meter = s is { Done: { } done, Total: > 0 } ? new TimelineMeter(done, s.Total.Value, Unit(w, s.Unit, system))
                : i == 1 && row.SizeBytes is > 0 and var bytes ? Download(w, bytes, s?.State)
                : s is null && row.Kind == BoardRow.System && i == 2 && row.Packages > 0 ? new TimelineMeter(0, row.Packages, Unit(w, "packages", system)) : null;
            // an install of system packages measures no time per step: only the running one has one, how long the install has run
            steps.Add(new TimelineStep(key, s?.State ?? UpdateStates.Wait, what, lines, seconds, meter) { Untimed = row.Kind == BoardRow.System && s?.State is UpdateStates.Done or UpdateStates.Failed });
        }
        var state = job is null ? row.State == UpdateStates.Running ? "running" : "ready" : job.Outcome == RunStates.Unknown ? "ready" : job.Outcome is null ? "running" : job.Outcome == UpdateStates.Done ? "done" : "failed";
        return new StepTimelineView(state, steps, job?.Outcome == RunStates.Unknown ? w.With("upd.unknown", ("reason", Code(w, job.Code))) : Result(w, row, job, state));
    }

    // the download of a source that counts no bytes keeps its meter in every state, so the step never changes its size: nothing of it until the step is done
    private static TimelineMeter Download(Words w, long bytes, string? state)
    {
        var (size, unit) = bytes >= 1_000_000 ? ((bytes + 500_000) / 1_000_000, "mb") : (Math.Max(1, (bytes + 500) / 1000), "kb");   // rounded as the size is written elsewhere
        var suffix = state is null or UpdateStates.Wait ? "_wait" : state == UpdateStates.Done ? "_done" : "_load";
        return new TimelineMeter(state == UpdateStates.Done ? size : 0, size, Unit(w, unit + suffix));
    }

    /// <summary>"about 2 minutes", only when the door says how long an update takes.</summary>
    public static string? About(Words w, int? seconds)
    {
        if (seconds is not > 0 and var s) return null;
        var minutes = Math.Max(1, (int)Math.Round(seconds.Value / 60.0, MidpointRounding.AwayFromZero));
        return minutes == 1 ? w["upd.about_minute"] : w.With("upd.about_minutes", ("n", minutes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static string Ready(Words w, BoardRow row)
    {
        var parts = w["updres.ready"];
        if (About(w, row.Seconds) is { } about) parts += " \u00b7 " + about;
        if (row is { Kind: UpdateStates.App, Startable: true }) parts += ", " + w["updres.back"];
        return parts;
    }

    private static string Result(Words w, BoardRow row, UpdateJob? job, string state) => state switch
    {
        "ready" => Ready(w, row),
        "done" => IsRepair(job) ? w[row.Restart ? "updres.rep_done_restart" : "updres.rep_done"] : row.Kind == BoardRow.System ? SystemDone(w, row.Name, row.Restart, job?.Held ?? 0) : w.With("updres.done", ("to", row.To ?? "")),
        "failed" => w.With(job!.Outcome == UpdateStates.PutBack ? "upd.put_back" : job.Outcome == RunStates.Unknown ? "upd.unknown" : "upd.failed", ("reason", Code(w, job.Code))),
        _ => job is null ? w["updres.unseen"] : w.With("updres.running", ("n", (ProgressOf(job).Step + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))),
    };

    // done means nothing is left; what still waits is said
    private static string SystemDone(Words w, string system, bool restart, int held)
    {
        if (held == 0) return w.For(system, restart ? "updres.sys_done_restart" : "updres.sys_done");
        var text = w.With(w.Key(system, held == 1 ? "updres.sys_held_one" : "updres.sys_held"), ("n", held.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return restart ? text + " \u00b7 " + w["updres.sys_restart_part"] : text;
    }

    // the keys of the lines every job of a kind has, so a page shows them before a start (docs/UPDATES-DOOR.md)
    private static string[][] DefaultLines(BoardRow row) => row.Kind switch
    {
        UpdateStates.Agent => [["none"], ["fetch"], ["verify", "replace"], ["restart", "reconnect"], ["version"]],
        BoardRow.System => SystemLines(false),      // nothing has run: no restart is due yet
        _ => [["keep", "data"], ["catalog", "image"], ["save", "check"], ["start", "healthy"], ["address", "version"]],
    };

    private static bool IsRepair(UpdateJob? job) => job?.Steps[0].Lines is [{ Key: "rep_order" }, ..];

    private static string[][] RepairLines(bool restart) => [["rep_order"], ["rep_fetch"], ["rep_setup"], ["sys_services", restart ? "sys_reboot" : "sys_noreboot"], ["sys_end", "sys_read"]];

    private static string[][] SystemLines(bool restart) => [["sys_versions"], ["sys_fetch"], ["sys_setup"], ["sys_services", restart ? "sys_reboot" : "sys_noreboot"], ["sys_end", "sys_read"]];
}
