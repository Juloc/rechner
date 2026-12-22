using Base.Core;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>One row of the updates page: an app, the agents of a machine, JulOS, or (kind <c>system</c>) the system packages of a machine.</summary>
public sealed record BoardRow(
    string Id, string Kind, string Name, string Machine, string? From, string? To, long? SizeBytes, bool Security, bool Restart, string State, bool Startable, int Packages = 0, UpdateJob? Job = null, bool Broken = false, IReadOnlyList<string>? Notes = null, int? Seconds = null)
{
    public const string System = "system";
}

/// <summary>The rows of one machine, or (<paramref name="Machine"/> null) the apps and JulOS. <paramref name="Os"/> is the machine's system.</summary>
public sealed record BoardGroup(string? Machine, string? Os, IReadOnlyList<BoardRow> Rows, DateTimeOffset? ListsCheckedAt = null, bool RefreshDenied = false, bool Docker = false);

/// <summary>A machine with nothing to update, one that could not be asked (a problem, or it is off), or one whose package lists are old.</summary>
public sealed record QuietMachine(string Name, HostProblem Problem, bool Off = false, DateTimeOffset? ListsCheckedAt = null, bool ListsOld = false, bool RefreshDenied = false, string Os = "", bool Docker = false);

/// <summary>A finished update the app knows of: an item of the door that was done or put back, or an install of system packages that worked. <paramref name="Id"/> is the item's id (its picture).</summary>
public sealed record PastUpdate(string Id, string Kind, string Name, string? Version, DateTimeOffset At, bool PutBack);

public sealed record UpdateBoard(Machines Machines, UpdateProblem Source, DateTimeOffset? CheckedAt, IReadOnlyList<BoardGroup> Groups, IReadOnlyList<QuietMachine> Quiet, IReadOnlyList<PastUpdate>? History = null)
{
    public IEnumerable<BoardRow> Rows => Groups.SelectMany(g => g.Rows);
}

public sealed record UpdateDetailQuery(string Id, string? Filter = null, string? Search = null);

/// <summary>
/// What the page of one update shows. <paramref name="Row"/> is null when it cannot be read (<paramref name="Source"/> or <paramref name="Problem"/> says why); <paramref name="Host"/> and <paramref name="Counts"/> are for the system packages of a machine.
/// </summary>
public sealed record UpdateDetail(BoardRow? Row, UpdateProblem Source, HostProblem Problem = HostProblem.None, HostUpdates? Host = null, UpdateCounts? Counts = null, bool RefreshDenied = false, bool RebootExpected = false, bool Wait = false, bool Blind = false);

public sealed record StartAllResult(int Started, int Refused);
