using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>The phases the agent names for a restart (<c>GET /v1/host/restart</c>). A word Rechner does not know is kept as it came: it is never taken for done.</summary>
public static class RestartPhases
{
    public const string Idle = "idle", Installing = "installing", Restarting = "restarting", Returning = "returning", Done = "done", Partial = "partial", Failed = "failed";

    public static bool Runs(string? phase) => phase is Installing or Restarting or Returning;
}

/// <summary>A container the agent names after a restart: healed (<c>address</c>, <c>started</c>) or still missing. The name is cut to 60 characters and is data, never markup.</summary>
public sealed record RestartItem(string Name, string Code);

/// <summary>
/// What a machine says about its restart. <paramref name="Problem"/> other than None: it could not be asked (<see cref="HostProblem.TooOld"/>: the agent is older than this path, so it has no restart at all).
/// <paramref name="CanReboot"/> and <paramref name="CanUpdate"/> are the words of its permission file; true when they are not known (the agent refuses the order itself then).
/// </summary>
public sealed record RestartReading(
    HostProblem Problem = HostProblem.None, bool Needed = false, string? NewKernel = null, bool KernelWaits = false, string? Blocked = null, string Phase = RestartPhases.Idle, string? Job = null,
    IReadOnlyList<RestartItem>? Fixed = null, IReadOnlyList<RestartItem>? Missing = null, bool CanReboot = false, bool CanUpdate = false, string? Code = null);

/// <summary>What became of an order to restart or repair, with the agent's own code when it refused (<c>busy</c>, <c>docker_unavailable</c>, <c>not_partial</c> ...).</summary>
public sealed record RestartOrder(OrderResult Result, string? Code = null);

/// <summary>The words of the state of a restart in the table <c>restarts</c>.</summary>
public static class RestartStates
{
    public const string Running = "running", Done = "done", Partial = "partial", Failed = "failed";
}

/// <summary>
/// One restart Rechner ordered (the table <c>restarts</c>). <paramref name="Id"/> without dashes is the job number at the agent. <paramref name="Code"/>: <c>ok</c>, <c>not_checked</c>, <c>repair</c> (the way back runs again), <c>repaired</c>, <c>away</c>,
/// <c>timeout</c>, <c>not_started</c>, <c>failed</c>, <c>not_permitted</c>, <c>offline</c>, <c>refused</c> or the agent's own word.
/// </summary>
public sealed record RestartRun(Guid Id, string HostId, string Sub, Guid StartedBy, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string State, string? Code)
{
    public string Job => Id.ToString("N");
    public bool IsRepair => Code is "repair";
}

/// <summary>Where the restart row of a machine stands.</summary>
public enum RestartStage { Need, Running, Done, NotOk, Failed }

/// <summary>
/// The one restart row of a machine, made by <see cref="RestartRules.Row"/>. <paramref name="Word"/> is the key of the words of a running one, <paramref name="Name"/> a container it names (data), <paramref name="Count"/> how many are missing,
/// <paramref name="Repaired"/> that "Fix" brought it back, <paramref name="NotChecked"/> that the agent could not look at the containers, <paramref name="Reason"/> the key of why it did not work (none for an unknown code),
/// <paramref name="Offered"/> that a restart can be asked for again, <paramref name="Fixable"/> that "Fix" can help.
/// </summary>
public sealed record RestartRow(string HostId, string Machine, RestartStage Stage, bool Kernel = false, string? Word = null, int Percent = 0, string? Name = null, int Count = 0, bool Repaired = false,
    bool NotChecked = false, string? Reason = null, bool Offered = false, bool Fixable = false)
{
    /// <summary>The kernel is not installed yet: the restart puts it in first.</summary>
    public bool Waits { get; init; }
    /// <summary>A Proxmox host: the key asks the plain question of the machine (who may act).</summary>
    public bool Plain { get; init; }
}

/// <summary>What the question page shows: the machine's name, whether a restart is offered and whether one runs already.</summary>
/// <param name="Installs">The restart puts the waiting packages in first, all of them, because a kernel waits (<see cref="RestartRules.InstallsKernel"/>).</param>
/// <param name="Packages">How many those are; 0 when the machine did not say.</param>
public sealed record RestartQuestion(string Name, bool Offered, bool Running, bool Installs = false, int Packages = 0)
{
    /// <summary>Every package that goes in first is a kernel.</summary>
    public bool OnlyKernel { get; init; }
}
