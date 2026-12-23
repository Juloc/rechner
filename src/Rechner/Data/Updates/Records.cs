using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>Why the apps and agents that wait cannot be read (docs/UPDATES-DOOR.md of JulOS). <see cref="NoRight"/>: the connection lacks the right <c>updates</c>, or this JulOS has no updates door yet.</summary>
public enum UpdateProblem { None, NoRight, NoPerson, NotConnected, Away }

/// <summary>The words of the door for the state of an item and a step.</summary>
public static class UpdateStates
{
    public const string Ready = "ready", Running = "running", Done = "done", PutBack = "put_back", Failed = "failed", Wait = "wait", Unknown = "unknown";
    public const string App = "app", Agent = "agent", Julos = "julos";
}

/// <summary>One update that waits, as JulOS lists it: a store app, the agents of one machine, or JulOS itself.</summary>
public sealed record UpdateItem(
    string Id, string Kind, string? MachineId, string Machine, string Name, string? From, string To, bool Security, bool Restart, long? SizeBytes, string State, bool Startable, Guid? JobId,
    IReadOnlyList<string>? Notes = null, int? Seconds = null, DateOnly? NotesDate = null)
{
    /// <summary>What runs was not put in by the store (<see cref="RunningVersions"/>): the store would write its own recipe over the machine's file, so it is shown and not started.</summary>
    public bool ByHand { get; init; }
}

/// <summary><c>Skipped</c>: skips the source holds itself (item id to version); only the made-up source has any.</summary>
public sealed record UpdateListing(IReadOnlyList<UpdateItem> Items, DateTimeOffset? CheckedAt, UpdateProblem Problem = UpdateProblem.None, IReadOnlyDictionary<string, string>? Skipped = null)
{
    /// <summary>What really runs could not be read: no app update is started from this list, it could be a step back.</summary>
    public bool Unchecked { get; init; }

    public static UpdateListing Failed(UpdateProblem problem) => new([], null, problem);
}

public sealed record JobLine(string Key, string Text, string State);

public sealed record JobStep(string Key, string State, IReadOnlyList<JobLine> Lines, long? Done, long? Total, string? Unit, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt);

/// <summary>A job of an update: its five steps, the outcome (null while it runs), why, and the share done (0 to 1).</summary>
public sealed record UpdateJob(Guid Id, string ItemId, IReadOnlyList<JobStep> Steps, string? Outcome, string? Code, double Fraction, int Held = 0);

/// <summary>What a start was answered with: the job, or the code of the refusal.</summary>
public sealed record UpdateStart(Guid? JobId, string? Refusal)
{
    public static UpdateStart No(string code) => new(null, code);
}
