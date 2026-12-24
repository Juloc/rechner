using Base.Core;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>One row of the updates page: an app, the agents of a machine, JulOS, or (kind <c>system</c>) the system packages of a machine. <c>Mark</c> is what a skip remembers: the version that waits, for system packages the fingerprint of the set.</summary>
public sealed record BoardRow(
    string Id, string Kind, string Name, string Machine, string? From, string? To, long? SizeBytes, bool Security, bool Restart, string State, bool Startable, int Packages = 0, UpdateJob? Job = null, bool Broken = false, IReadOnlyList<string>? Notes = null, int? Seconds = null, string Mark = "", DateOnly? NotesDate = null,
    string? Why = null, DateTimeOffset? ListsCheckedAt = null, bool KernelWaits = false)
{
    /// <summary>Counts as open: it runs, or it waits and a press would install something.</summary>
    public bool Open => State == UpdateStates.Running || State == UpdateStates.Ready && Why != SystemRunRules.AllKept;

    public const string System = "system";
}

/// <summary>The rows of one machine, or (<paramref name="Machine"/> null) the apps and JulOS. <paramref name="Os"/> is the machine's system.</summary>
public sealed record BoardGroup(string? Machine, string? Os, IReadOnlyList<BoardRow> Rows, DateTimeOffset? ListsCheckedAt = null, bool RefreshDenied = false, bool Docker = false, bool ListsOld = false, HostProblem Problem = HostProblem.None, bool Off = false);

/// <summary>A machine with nothing to update, one that could not be asked (a problem, or it is off), or one whose package lists are old.</summary>
public sealed record QuietMachine(string Name, HostProblem Problem, bool Off = false, DateTimeOffset? ListsCheckedAt = null, bool ListsOld = false, bool RefreshDenied = false, string Os = "", bool Docker = false, int Skipped = 0);

/// <summary>A finished update the app knows of: an item of the door that was done or put back, or an install of system packages that worked. <paramref name="Id"/> is the item's id (its picture).</summary>
public sealed record PastUpdate(string Id, string Kind, string Name, string? Version, DateTimeOffset At, bool PutBack, string Machine = "");

public sealed record UpdateBoard(Machines Machines, UpdateProblem Source, DateTimeOffset? CheckedAt, IReadOnlyList<BoardGroup> Groups, IReadOnlyList<QuietMachine> Quiet, IReadOnlyList<PastUpdate>? History = null, IReadOnlyList<BoardRow>? Skipped = null,
    IReadOnlyList<RestartRow>? Restarts = null, bool Restarting = false)
{
    /// <summary>The store of JulOS, where the owner gives this app the right that is missing; null when nothing is missing or the address is not known.</summary>
    public string? Store { get; init; }

    /// <summary>The last "Update all" of this person, while it is fresh.</summary>
    public UpdateBatch? Batch { get; init; }

    /// <summary>The rows that count: the skipped ones are apart (<see cref="Skipped"/>).</summary>
    public IEnumerable<BoardRow> Rows => Groups.SelectMany(g => g.Rows);
}

/// <summary>What one press on "Update all" started (item ids) and how many starts were refused. <paramref name="Ended"/> is when it was first seen that none of them runs any more (for a source that says no time of its own).</summary>
public sealed record UpdateBatch(IReadOnlySet<string> Started, int Refused, DateTimeOffset? Ended = null);

public sealed record UpdateDetailQuery(string Id, string? Filter = null, string? Search = null);

/// <summary>
/// What the page of one update shows. <paramref name="Row"/> is null when it cannot be read (<paramref name="Source"/> or <paramref name="Problem"/> says why); <paramref name="Host"/> and <paramref name="Counts"/> are for the system packages of a machine.
/// </summary>
public sealed record UpdateDetail(BoardRow? Row, UpdateProblem Source, HostProblem Problem = HostProblem.None, HostUpdates? Host = null, UpdateCounts? Counts = null, bool RefreshDenied = false, bool RebootExpected = false, bool Wait = false, bool Blind = false, bool Skipped = false, PackageProgram? Program = null, HostUpdates? Whole = null);

/// <summary>A start: <c>Skipped</c> says the person's page knew that the update is put aside, so a page drawn before a skip starts nothing.</summary>
public sealed record UpdateOrder(string Id, bool Skipped = false);

/// <summary>A row of <c>update_skips</c>.</summary>
public sealed record Skip(string ItemId, string Version, DateTimeOffset At);

public sealed record StartAllResult(int Started, int Refused);
