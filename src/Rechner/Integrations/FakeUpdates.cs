using Rechner.Updates;

namespace Rechner;

/// <summary>
/// Made-up updates for development (no JulOS): JulOS and the Docker app (no button yet), two more apps and the agents of two made-up machines. A started job plays the five steps in <see cref="Seconds"/> seconds from the clock;
/// <see cref="PutBackId"/> ends put back at the restart. Kept per person in memory, nothing is installed anywhere.
/// </summary>
public sealed class FakeUpdates(TimeProvider time) : IUpdateSource
{
    public const int Seconds = 20, StepSeconds = Seconds / 5;
    public const string PutBackId = "app:notes";
    private const int FailsAt = 3;       // restart

    private sealed record Started(Guid Job, DateTimeOffset At);

    private readonly object _gate = new();
    private readonly Dictionary<(string Person, string Id), Started> _jobs = [];

    private static readonly UpdateItem[] All =
    [
        new("julos", UpdateStates.Julos, null, "JulOS", "JulOS", "1.0.1", "1.0.2", false, true, null, UpdateStates.Ready, false, null),
        new("app:docker", UpdateStates.App, null, "JulOS", "Docker app", "1.6.0", "1.6.1", false, true, null, UpdateStates.Ready, false, null),
        new("app:todo", UpdateStates.App, null, "JulOS", "Todo", "1.3.0", "1.3.1", false, true, null, UpdateStates.Ready, true, null),
        new(PutBackId, UpdateStates.App, null, "JulOS", "Notes", "2.0.0", "2.1.0", false, true, null, UpdateStates.Ready, true, null),
        new("agent:" + FakeHosts.Heim, UpdateStates.Agent, FakeHosts.Heim, "Heimserver", "JulOS agent", "0.14.0", "0.15.0", false, true, 48_210, UpdateStates.Ready, true, null),
        new("agent:" + FakeHosts.Pve, UpdateStates.Agent, FakeHosts.Pve, "Proxmox", "JulOS agent", "0.14.0", "0.15.0", false, true, 48_210, UpdateStates.Ready, true, null),
    ];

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
        lock (_gate) return [.. All.Select(i => Now(person, i)).OfType<UpdateItem>()];
    }

    public ValueTask<UpdateListing> List(string? person, CancellationToken ct = default) =>
        new(new UpdateListing(Items(person ?? ""), time.GetUtcNow()));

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
            var read = lines[i].Select((key, n) => new JobLine(key, key, half ? n == 0 ? state : UpdateStates.Wait : state)).ToList();
            DateTimeOffset? started = state == UpdateStates.Wait ? null : job.At.AddSeconds(i * StepSeconds);
            DateTimeOffset? ended = state is UpdateStates.Done or UpdateStates.Failed ? job.At.AddSeconds((i + 1) * StepSeconds) : null;
            steps.Add(new JobStep(BoardRules.StepKeys[i], state, read, null, null, null, started, ended));
        }
        var outcome = back ? UpdateStates.PutBack : at >= 5 ? UpdateStates.Done : null;
        var fraction = Math.Round(steps.Sum(s => s.State == UpdateStates.Done ? 1.0 : s.State == UpdateStates.Running ? 0.5 : 0) / 5, 2);
        return new UpdateJob(job.Job, id, steps, outcome, outcome switch { UpdateStates.Done => "ok", UpdateStates.PutBack => "rolled_back", _ => null }, fraction);
    }
}
