namespace Rechner.Updates;

/// <summary>A package of an install as it was before the order: the version that was installed and the one it was to become.</summary>
public sealed record RunPackage(string Name, string From, string To);

/// <summary>The words of the state of an install. <see cref="Unknown"/>: how it ended cannot be told (never taken for done).</summary>
public static class RunStates
{
    public const string Running = "running", Done = "done", Failed = "failed", Unknown = "unknown";
}

/// <summary>
/// One install of all system packages of a machine (the table <c>system_updates</c>). <paramref name="Id"/> without dashes is the job number at the agent. <paramref name="Sub"/> is the JulOS person it was ordered for (the follower asks as that person).
/// <paramref name="Code"/> is a stable result code (<c>ok</c>, <c>failed</c>, <c>repair</c>, <c>lost</c>, <c>interrupted</c>, <c>timeout</c>, <c>not_permitted</c>, <c>busy</c>, <c>offline</c>, <c>refused</c>); <paramref name="Restart"/> whether the machine needs a restart
/// (expected before the end, the agent's word after it).
/// </summary>
public sealed record SystemRun(
    Guid Id, string HostId, string Sub, Guid StartedBy, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, IReadOnlyList<RunPackage> Packages, int Done, int Total, string State, string? Code, bool Restart)
{
    public string Job => Id.ToString("N");
}
