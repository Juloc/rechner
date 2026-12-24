using System.Collections.Concurrent;
using Base.Web;

namespace Rechner.Hosts;

/// <summary>
/// Tells the open pages of the machines (Overview, Performance, Processes, Services) to read their numbers again. The page and its part call <see cref="Watch"/> on every request; a page is named only while somebody watched it
/// within the last <see cref="Kept"/> periods, so it costs nothing once it is left. A period is never shorter than the time the source keeps its answer (<c>JulosHosts</c>: machines and processes 5 s, services 30 s).
/// One stream for the four pages, a topic per person; the event names the page's region. <see cref="Tick"/> is public so a test runs one round at a time.
/// </summary>
public sealed class HostsTicker(LiveHub live, TimeProvider time) : BackgroundService
{
    public const string Stream = "/api/live/hosts";
    public const string Overview = "overview", Performance = "performance", Processes = "processes", Services = "services";
    public static readonly TimeSpan Step = TimeSpan.FromSeconds(5);
    public const int Kept = 3;
    /// <summary>How long a reading may fail before a view says so instead of keeping its old numbers.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<(Guid Person, string View), (DateTimeOffset Since, DateTimeOffset Last)> _failing = new();

    private readonly ConcurrentDictionary<(Guid Person, string Page), DateTimeOffset> _until = new();
    private long _ticks;

    public static TimeSpan Period(string page) => page switch { Services => 6 * Step, Overview => 2 * Step, _ => Step };

    public static string Topic(Guid person) => "hosts:" + person.ToString("N");

    public void Watch(Guid person, string page) => _until[(person, page)] = time.GetUtcNow() + Kept * Period(page);

    public bool Watching(Guid person, string page) => _until.TryGetValue((person, page), out var until) && until > time.GetUtcNow();

    /// <summary>Notes that a view could not be read; true once it has failed for <see cref="Patience"/>. A long pause between two asks starts the count again.</summary>
    public bool Failing(Guid person, string view)
    {
        var now = time.GetUtcNow();
        var run = _failing.AddOrUpdate((person, view), (now, now), (_, old) => now - old.Last > 3 * Patience ? (now, now) : (old.Since, now));
        return now - run.Since >= Patience;
    }

    public void Answered(Guid person, string view) => _failing.TryRemove((person, view), out _);

    public void Tick()
    {
        var round = Interlocked.Increment(ref _ticks);
        var now = time.GetUtcNow();
        foreach (var entry in _failing)
            if (now - entry.Value.Last > 3 * Patience) _failing.TryRemove(entry);
        foreach (var entry in _until)
            if (entry.Value <= now) _until.TryRemove(entry);
            else if (round % (Period(entry.Key.Page).Ticks / Step.Ticks) == 0) live.PublishRegion(Topic(entry.Key.Person), entry.Key.Page);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(Step, time, stoppingToken); }
            catch (OperationCanceledException) { return; }
            Tick();
        }
    }
}
