using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>A package of an install as it was before the order: the version that was installed and the one it was to become.</summary>
/// <param name="Security">It closed a security hole: the tag of the page stays when the install is done.</param>
public sealed record RunPackage(string Name, string From, string To, bool Security = false)
{
    // what the page's table and size say about it, noted right after the order, so the page of the run stays as it was when the machine names the package no more
    public PackageKind? Kind { get; init; }
    public int SizeKb { get; init; }
    public string? Source { get; init; }
    public bool Kernel { get; init; }

    public PackageUpdate AsPackage() => new(Name, From, To, Kind ?? (Security ? PackageKind.Security : PackageKind.Normal), SizeKb, Source ?? "", Kernel);
}

/// <summary>The words of the state of an install. <see cref="Unknown"/>: how it ended cannot be told (never taken for done).</summary>
public static class RunStates
{
    public const string Running = "running", Done = "done", Failed = "failed", Unknown = "unknown";
}

/// <summary>
/// One install of all system packages of a machine (the table <c>system_updates</c>). <paramref name="Id"/> without dashes is the job number at the agent. <paramref name="Sub"/> is the JulOS person it was ordered for (the follower asks as that person).
/// <paramref name="Code"/> is a stable result code (<c>ok</c>, <c>failed</c>, <c>repair</c>, <c>lost</c>, <c>interrupted</c>, <c>timeout</c>, <c>not_started</c>, <c>not_permitted</c>, <c>offline</c>, <c>refused</c>); <paramref name="Restart"/> whether the machine needs a restart
/// (expected before the end, the agent's word after it). <paramref name="Confirmed"/>: the agent is known to have the job; <paramref name="Held"/>: packages still waiting after a job that ended well. For an outcome nobody can tell: <paramref name="Seen"/> is the last reading of the machine,
/// <paramref name="SeenAt"/> since when it has not changed, <paramref name="Over"/> that no package program runs for this run any more,
/// <paramref name="IdleSince"/> since when the process list has shown none.
/// </summary>
public sealed record SystemRun(
    Guid Id, string HostId, string Sub, Guid StartedBy, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, IReadOnlyList<RunPackage> Packages, int Done, int Total, string State, string? Code, bool Restart, bool Confirmed = false, int Held = 0,
    string? Seen = null, DateTimeOffset? SeenAt = null, bool Over = false, DateTimeOffset? IdleSince = null)
{
    public string Job => Id.ToString("N");

    /// <summary>A repair of half set up packages: it has no packages of its own (an install always has some).</summary>
    public bool IsRepair => Total == 0 && Packages.Count == 0;
}

/// <summary>What the question about an install showed and the person confirmed: the packages (<see cref="SystemRunRules.Seen"/> of each) and whether it said a restart and docker.</summary>
public sealed record SystemStart(string HostId, IReadOnlySet<string> Shown, bool Restart, bool Containers);
