using Rechner.Updates;

namespace Rechner;

/// <summary>
/// Made-up updates for development (no JulOS), the ones of the agreed design: JulOS, three apps, the agents of two made-up machines and three finished updates. A started job plays the five steps in <see cref="Seconds"/> seconds from the clock;
/// <see cref="PutBackId"/> ends put back at the restart. Kept per person in memory, nothing is installed anywhere.
/// </summary>
public sealed class FakeUpdates(TimeProvider time, FakeSet? set = null) : IUpdateSource
{
    public const int Seconds = 20, StepSeconds = Seconds / 5;
    public const string PutBackId = "app:jularr";
    public const string SkippedId = "app:photos", SkippedVersion = "1.4.0";
    private const int FailsAt = 3;       // restart

    private sealed record Started(Guid Job, DateTimeOffset At);

    private readonly object _gate = new();
    private readonly Dictionary<(string Person, string Id), Started> _jobs = [];

    private const long MB = 1_000_000;

    private static UpdateItem App(string id, string name, string from, string to, long size, bool security, params string[] notes) =>
        new(id, UpdateStates.App, null, "JulOS", name, from, to, security, true, size, UpdateStates.Ready, true, null, notes, 120);

    private static UpdateItem Agent(string host, string machine) =>
        new("agent:" + host, UpdateStates.Agent, host, machine, "JulOS agent", "0.14.2", "0.15.0", false, true, 48_000, UpdateStates.Ready, true, null, ["neu: Fortschritt Schritt für Schritt | Du siehst live, was der Agent gerade tut."], 30);

    // the notes of the agreed design, in the shape a door hands them on (NoteRules)
    private static readonly UpdateItem[] All =
    [
        new("julos", UpdateStates.Julos, null, "JulOS", "JulOS", "1.0.1", "1.0.2", false, false, 84 * MB, UpdateStates.Ready, true, null,
            ["neu: Updates-Knopf neben der Uhr | Zahl und Fortschritt siehst du immer, ohne etwas zu öffnen.", "besser: Anmeldung schneller | Die Startseite steht sofort da.", "fix: 3 Fehler behoben | Fenster merken sich ihre Größe wieder."], 120),
        App("app:docker", "Docker-App", "1.6.0", "1.6.1", 61 * MB, false, "neu: Größe jeder Sicherung | Bei den Volumes steht, wie viel Platz die Sicherung braucht.", "fix: 2 Fehler behoben | Lange Namen brechen nicht mehr um."),
        App("app:finance", "Finanzen", "2.2.0", "2.3.0", 72 * MB, false, "neu: Belege direkt an der Buchung | Foto oder PDF anhängen, es bleibt an der Buchung.", "neu: Budgets je Monat | Mit Hinweis, bevor es eng wird.",
            "besser: Diagramme im neuen Look | Ruhiger, mit Werten direkt an den Säulen."),
        App(PutBackId, "Jularr", "1.8.0", "1.9.0", 95 * MB, true, "sicher: Anmeldung abgesichert | Schließt eine Lücke, bitte bald einspielen.", "neu: Favoriten je Medium | Filme, Serien und Bücher haben eigene Listen."),
        App(SkippedId, "Fotos", "1.3.0", SkippedVersion, 44 * MB, false),
        Agent(FakeHosts.Heim, "Heimserver"),
        Agent(FakeHosts.Werk, "Büro-PC"),
    ];

    // how many days ago the notes of an update are dated
    private static readonly Dictionary<string, int> NoteAge = new() { ["julos"] = 1, ["app:docker"] = 2, ["app:finance"] = 1, [PutBackId] = 0, ["agent:" + FakeHosts.Heim] = 3, ["agent:" + FakeHosts.Werk] = 3 };

    private UpdateItem Dated(UpdateItem item) => NoteAge.TryGetValue(item.Id, out var days) ? item with { NotesDate = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-days) } : item;

    // "Fotos 1.4.0" (in the big set two more) is put aside until the person shows it again
    private readonly HashSet<(string Person, string Id)> _shown = [];

    private Dictionary<string, string> Held(string person)
    {
        lock (_gate) return (set?.Big == true ? FakeBigSet.Skipped : new Dictionary<string, string> { [SkippedId] = SkippedVersion }).Where(s => !_shown.Contains((person, s.Key))).ToDictionary();
    }

    public void Shown(string? person, string id)
    {
        lock (_gate) _shown.Add((person ?? "", id));
    }

    // the finished updates of the agreed design ("last"): how many days back, the clock, and whether it was put back
    private sealed record Before(UpdateItem Item, int Days, int Hour, int Minute);

    private static Before Old(string id, string name, string to, string state, int days, int minute) =>
        new(new UpdateItem(id, UpdateStates.App, null, "JulOS", name, null, to, false, true, null, state, false, Guid.Parse($"0000000{days}-0000-4000-8000-000000000000")), days, 3, minute);

    private static readonly Before[] Past =
    [
        Old("app:calendar", "Kalender", "1.4.0", UpdateStates.Done, 2, 12),
        Old("app:mail", "Mail", "1.2.1", UpdateStates.PutBack, 3, 5),
        Old("app:nas", "NAS", "0.9.0", UpdateStates.Done, 4, 0),
    ];

    private DateTimeOffset EndOf(Before b)
    {
        var end = new DateTimeOffset(time.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero).AddDays(-(b.Days - 1)).AddHours(b.Hour).AddMinutes(b.Minute);
        // always more than a day ago, so it is history and no row (BoardRules.IsPast), also in the first hours of a day
        return time.GetUtcNow() - end > BoardRules.ShowRunFor ? end : end.AddDays(-1);
    }

    private UpdateJob Finished(Before b)
    {
        var end = EndOf(b);
        var state = b.Item.State == UpdateStates.PutBack ? UpdateStates.Failed : UpdateStates.Done;
        var steps = BoardRules.StepKeys.Select((key, i) => new JobStep(key, i == 4 ? state : UpdateStates.Done, [], null, null, null, end.AddMinutes(-1), end)).ToList();
        return new UpdateJob(b.Item.JobId!.Value, b.Item.Id, steps, b.Item.State, null, 1);
    }

    /// <summary>When the made-up door last looked: tonight at half past one.</summary>
    private DateTimeOffset CheckedAt()
    {
        var at = new DateTimeOffset(time.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero).AddMinutes(90);
        return at > time.GetUtcNow() ? at.AddDays(-1) : at;
    }

    private static bool PutsBack(string id) => id == PutBackId;

    private int Elapsed(Started s) => (int)Math.Max(0, (time.GetUtcNow() - s.At).TotalSeconds);

    private static bool Ended(string id, int elapsed) => elapsed >= (PutsBack(id) ? FailsAt + 1 : 5) * StepSeconds;

    private UpdateItem? Now(string person, UpdateItem item)
    {
        if (!_jobs.TryGetValue((person, item.Id), out var job)) return item;
        var elapsed = Elapsed(job);
        if (!Ended(item.Id, elapsed)) return item with { State = UpdateStates.Running, JobId = job.Job };
        if (PutsBack(item.Id)) return item with { State = UpdateStates.PutBack, JobId = job.Job };
        // a done one stays for an hour, then the made-up update waits again, so a preview can be played more than once
        return elapsed < 3600 ? item with { State = UpdateStates.Done, JobId = job.Job } : item;
    }

    private List<UpdateItem> Items(string person)
    {
        lock (_gate) return [.. Waits.Select(i => Now(person, Dated(i))).OfType<UpdateItem>(), .. Past.Select(b => b.Item).Where(p => Waits.All(w => w.Id != p.Id))];
    }

    // the big set names some of the apps that are done in the agreed one: they wait there, so they are no history
    private IReadOnlyList<UpdateItem> Waits => set?.Big == true ? FakeBigSet.Items() : All;

    public ValueTask<UpdateListing> List(string? person, CancellationToken ct = default) =>
        new(new UpdateListing(Items(person ?? ""), CheckedAt(), Skipped: Held(person ?? "")));

    public int Waiting(string? person) => Items(person ?? "").Count(i => i.State is UpdateStates.Ready or UpdateStates.Running);

    public ValueTask<UpdateStart> Start(string? person, string id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var item = Items(person ?? "").FirstOrDefault(i => i.Id == id);
            var refusal = item is null ? "not_found" : !item.Startable ? "not_yet" : item.State == UpdateStates.Running ? "running" : item.State == UpdateStates.Done ? "current" : null;
            if (refusal is not null) return new(UpdateStart.No(refusal));
            var job = Guid.CreateVersion7(time.GetUtcNow());
            _jobs[(person ?? "", id)] = new Started(job, time.GetUtcNow());
            return new(new UpdateStart(job, null));
        }
    }

    public ValueTask<UpdateJob?> Job(string? person, Guid jobId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            foreach (var ((who, id), job) in _jobs)
                if (who == (person ?? "") && job.Job == jobId) return new(Play(id, job));
            if (Past.FirstOrDefault(b => b.Item.JobId == jobId) is { } old) return new(Finished(old));
            return new((UpdateJob?)null);
        }
    }

    // the lines of the door (JulOS's UpdateSteps), by kind and step
    private static readonly string[][] AppLines = [["keep", "data"], ["catalog", "image"], ["save", "check"], ["start", "healthy"], ["address", "version"]];
    private static readonly string[][] AgentLines = [["none"], ["fetch"], ["verify", "replace"], ["restart", "reconnect"], ["version"]];

    private UpdateJob Play(string id, Started job)
    {
        var elapsed = Elapsed(job);
        var lines = id.StartsWith("agent:", StringComparison.Ordinal) ? AgentLines : AppLines;
        var at = Math.Min(elapsed / StepSeconds, 5);
        var back = PutsBack(id) && at > FailsAt;
        var steps = new List<JobStep>();
        for (var i = 0; i < 5; i++)
        {
            var state = back ? i < FailsAt ? UpdateStates.Done : i == FailsAt ? UpdateStates.Failed : UpdateStates.Wait
                : i < at ? UpdateStates.Done : i == at ? UpdateStates.Running : UpdateStates.Wait;
            var half = state is UpdateStates.Running or UpdateStates.Failed;
            // the lines of the running step are ticked one by one, each after its share of the step
            var ticked = state == UpdateStates.Running ? elapsed % StepSeconds * lines[i].Length / StepSeconds : 0;
            var read = lines[i].Select((key, n) => new JobLine(key, key, !half ? state : state == UpdateStates.Failed ? n == 0 ? state : UpdateStates.Wait : n < ticked ? UpdateStates.Done : UpdateStates.Wait)).ToList();
            DateTimeOffset? started = state == UpdateStates.Wait ? null : job.At.AddSeconds(i * StepSeconds);
            DateTimeOffset? ended = state is UpdateStates.Done or UpdateStates.Failed ? job.At.AddSeconds((i + 1) * StepSeconds) : null;
            var size = Waits.FirstOrDefault(a => a.Id == id)?.SizeBytes;
            var (total, unit) = size is >= MB ? (size.Value / MB, "MB") : (size / 1000, "KB");
            long? count = i != 1 || size is null ? null : state == UpdateStates.Done ? total : state == UpdateStates.Running ? total * (elapsed % StepSeconds + 1) / (StepSeconds + 1) : 0;
            steps.Add(new JobStep(BoardRules.StepKeys[i], state, read, count, count is null ? null : total, count is null ? null : unit, started, ended));
        }
        var outcome = back ? UpdateStates.PutBack : at >= 5 ? UpdateStates.Done : null;
        var fraction = Math.Round(steps.Sum(s => s.State == UpdateStates.Done ? 1.0 : s.State == UpdateStates.Running ? 0.5 : 0) / 5, 2);
        return new UpdateJob(job.Job, id, steps, outcome, outcome switch { UpdateStates.Done => "ok", UpdateStates.PutBack => "rolled_back", _ => null }, fraction);
    }
}
