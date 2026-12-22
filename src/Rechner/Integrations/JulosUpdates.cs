using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rechner.Updates;

namespace Rechner;

/// <summary>
/// The updates door of JulOS (<c>/api/updates/v1</c>, right <c>updates</c>; docs/UPDATES-DOOR.md of JulOS): the list, the start and the job. Only the count of what waits is kept (for the badge): the door only reads what JulOS has stored. Everything of an answer is checked and bounded;
/// an entry that is no entry is left out, an answer that is no answer is <see cref="UpdateProblem.Away"/>. A door that does not exist (404 without a code, an older JulOS) reads like the missing right.
/// </summary>
public sealed partial class JulosUpdates : IUpdateSource, IDisposable
{
    public const string Path = "/api/updates/v1";
    public const int MaxItems = 500;
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(10), StartLimit = TimeSpan.FromSeconds(90);

    /// <summary>The refusals the app has words for; any other code is <c>failed</c>.</summary>
    public static readonly string[] Refusals =
        ["not_found", "unknown_person", "bad_request", "not_yet", "running", "current", "too_old", "install_busy", "not_installed", "exists", "unreachable", "docker_unreachable", "docker_not_connected", "no_file", "not_permitted", "away", "failed"];

    private readonly ConcurrentDictionary<string, int> _waiting = new();
    private readonly IHubLink _link;
    private readonly HttpClient _http;

    public JulosUpdates(IHubLink link, HttpMessageHandler? handler = null)
    {
        _link = link;
        _http = HubHttp.Client(handler);
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"^(julos|app:[A-Za-z0-9][A-Za-z0-9._-]{0,59}|agent:[A-Za-z0-9-]{1,60})\z")]
    private static partial Regex ItemId();

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,39}\z")]
    private static partial Regex Word();

    public static bool IsItemId(string? id) => id is not null && ItemId().IsMatch(id);

    private static UpdateProblem Of(HubHttp.Reply r) => !r.Reached ? UpdateProblem.Away : r.Status switch
    {
        200 => UpdateProblem.None,
        401 or 403 => UpdateProblem.NoRight,
        404 when r.Code == "unknown_person" => UpdateProblem.NoPerson,
        404 when r.Code.Length == 0 => UpdateProblem.NoRight,
        _ => UpdateProblem.Away,
    };

    public async ValueTask<UpdateListing> List(string? person, CancellationToken ct = default)
    {
        if (await _link.Open(ct) is not { } door) return UpdateListing.Failed(UpdateProblem.NotConnected);
        if (person is null) return UpdateListing.Failed(UpdateProblem.NoPerson);
        var reply = await HubHttp.Send(_http, door, person, HttpMethod.Get, Path, null, ReadLimit, ct);
        if (Of(reply) is var problem && problem != UpdateProblem.None) return UpdateListing.Failed(problem);
        if (reply.Body.ValueKind != JsonValueKind.Object || !reply.Body.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array) return UpdateListing.Failed(UpdateProblem.Away);
        var items = new List<UpdateItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in list.EnumerateArray())
        {
            if (items.Count >= MaxItems) break;
            if (Item(e) is { } item && seen.Add(item.Id)) items.Add(item);
        }
        _waiting[person] = items.Count(i => i.State is UpdateStates.Ready or UpdateStates.Running);
        return new UpdateListing(items, Time(reply.Body, "checkedAt"));
    }

    private static UpdateItem? Item(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var id = Text(e, "id", 100);
        var kind = Text(e, "kind", 10);
        var state = Text(e, "state", 10);
        var name = Text(e, "name", 100);
        var to = Text(e, "to", 60);
        if (!IsItemId(id) || kind is not (UpdateStates.App or UpdateStates.Agent or UpdateStates.Julos) || name is null || to is null
            || state is not (UpdateStates.Ready or UpdateStates.Running or UpdateStates.Done or UpdateStates.PutBack or UpdateStates.Failed)) return null;
        long? size = e.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var bytes) && bytes >= 0 ? bytes : null;
        return new UpdateItem(id!, kind, Text(e, "machineId", 60), Text(e, "machine", 100) ?? "", name, Text(e, "from", 60), to, Flag(e, "security"), Flag(e, "restart"), size, state,
            !e.TryGetProperty("startable", out var st) || st.ValueKind != JsonValueKind.False,      // absent means true
            Guid.TryParse(Text(e, "jobId", 40), out var job) ? job : null,
            Notes(e), Number(e, "seconds") is > 0 and <= 86_400 and var seconds ? (int)seconds : null, Day(e, "notesDate"));
    }

    // optional: what is new, at most NoteRules.Max lines of NoteRules.Length characters (read further in NoteRules)
    private static IReadOnlyList<string>? Notes(JsonElement e)
    {
        if (!e.TryGetProperty("notes", out var v) || v.ValueKind != JsonValueKind.Array) return null;
        var lines = v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 }).Take(NoteRules.Max)
            .Select(x => NoteRules.Cut(x.GetString()!)).ToList();
        return lines.Count > 0 ? lines : null;
    }

    private static DateOnly? Day(JsonElement e, string name) =>
        DateOnly.TryParseExact(Text(e, name, 10), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;

    public int Waiting(string? person) => person is not null && _waiting.TryGetValue(person, out var n) ? n : 0;

    public async ValueTask<UpdateStart> Start(string? person, string id, CancellationToken ct = default)
    {
        if (await _link.Open(ct) is not { } door) return UpdateStart.No("not_permitted");
        if (person is null) return UpdateStart.No("unknown_person");
        var reply = await HubHttp.Send(_http, door, person, HttpMethod.Post, Path + "/start", new { id }, StartLimit, ct);
        if (!reply.Reached) return UpdateStart.No("away");
        if (reply.Status == 200)
            return reply.Body.ValueKind == JsonValueKind.Object && Guid.TryParse(Text(reply.Body, "jobId", 40), out var job) ? new UpdateStart(job, null) : UpdateStart.No("failed");
        var code = reply.Code;
        if (Refusals.Contains(code)) return UpdateStart.No(code);
        return UpdateStart.No(reply.Status is 401 or 403 || (reply.Status == 404 && code.Length == 0) ? "not_permitted" : "failed");
    }

    public async ValueTask<UpdateJob?> Job(string? person, Guid jobId, CancellationToken ct = default)
    {
        if (await _link.Open(ct) is not { } door || person is null) return null;
        var reply = await HubHttp.Send(_http, door, person, HttpMethod.Get, Path + "/jobs/" + jobId.ToString("D"), null, ReadLimit, ct);
        return Of(reply) == UpdateProblem.None ? ReadJob(reply.Body, jobId) : null;
    }

    /// <summary>A job of exactly the five steps in their order; anything else is no job.</summary>
    private static UpdateJob? ReadJob(JsonElement b, Guid jobId)
    {
        if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() != BoardRules.StepKeys.Length) return null;
        var result = new List<JobStep>();
        var i = 0;
        foreach (var s in steps.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object || Text(s, "key", 20) != BoardRules.StepKeys[i++]) return null;
            var state = Text(s, "state", 10);
            if (state is not (UpdateStates.Wait or UpdateStates.Running or UpdateStates.Done or UpdateStates.Failed)) return null;
            if (!s.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() > 20) return null;
            var read = new List<JobLine>();
            foreach (var l in lines.EnumerateArray())
            {
                if (l.ValueKind != JsonValueKind.Object) return null;
                var lineState = Text(l, "state", 10);
                var key = Text(l, "key", 40);
                read.Add(new JobLine(key is not null && Word().IsMatch(key) ? key : "", Text(l, "text", 200) ?? "", lineState is UpdateStates.Running or UpdateStates.Done or UpdateStates.Failed ? lineState : UpdateStates.Wait));
            }
            result.Add(new JobStep(BoardRules.StepKeys[i - 1], state, read, Number(s, "done"), Number(s, "total"), Text(s, "unit", 12), Time(s, "startedAt"), Time(s, "endedAt")));
        }
        var outcome = Text(b, "outcome", 10);
        if (outcome is not (null or UpdateStates.Done or UpdateStates.PutBack or UpdateStates.Failed)) return null;
        var code = Text(b, "code", 40);
        var fraction = b.TryGetProperty("fraction", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : 0;
        return new UpdateJob(jobId, Text(b, "item", 100) ?? "", result, outcome, code is not null && Word().IsMatch(code) ? code : null, fraction);
    }

    private static string? Text(JsonElement e, string name, int max) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Length <= max ? s : s[..max] : null;

    private static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static long? Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n >= 0 ? n : null;

    private static DateTimeOffset? Time(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var t) ? t : null;
}
