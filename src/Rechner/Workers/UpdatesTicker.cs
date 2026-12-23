using System.Collections.Concurrent;
using Base.Web;

namespace Rechner.Updates;

/// <summary>
/// Tells the open updates pages to read themselves again while something runs: the pages' service calls <see cref="Watch"/> when it saw a running update, and for a short while after it the region of that person is named every <see cref="Every"/>.
/// A person who closes the page stops asking, so the watch ends by itself. The page itself asks JulOS; this only says "look again".
/// </summary>
public sealed class UpdatesTicker(LiveHub live, TimeProvider time) : BackgroundService
{
    public const string Region = "updates", Stream = "/api/live/updates";
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2), Keep = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _until = new();

    public static string Topic(Guid person) => "updates:" + person.ToString("N");

    public void Watch(Guid person) => _until[person] = time.GetUtcNow() + Keep;

    public bool Watching(Guid person) => _until.TryGetValue(person, out var until) && until > time.GetUtcNow();

    public void Tick()
    {
        var now = time.GetUtcNow();
        foreach (var (person, until) in _until)
            if (until > now) live.PublishRegion(Topic(person), Region);
            else _until.TryRemove(person, out _);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(Every, time, stoppingToken); }
            catch (OperationCanceledException) { return; }
            Tick();
        }
    }
}
