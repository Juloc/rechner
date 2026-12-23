namespace Rechner.Hosts;

/// <summary>What became of an order to an agent (a refresh or an install).</summary>
public enum OrderResult
{
    /// <summary>The agent took it (and may have finished it): its job list says how it ended.</summary>
    Taken,
    /// <summary>No answer in time, the link broke, or nothing came back: the order may run on the machine. Not a failure; the job list says.</summary>
    Pending,
    /// <summary>The machine's permission file does not allow it.</summary>
    NotPermitted,
    /// <summary>Another writing job runs on the machine (or the door is full).</summary>
    Busy,
    /// <summary>Not sent: the machine has no agent, or it was not connected before the order.</summary>
    Offline,
    /// <summary>Not ordered: the machine is not the person's, the connection is not allowed, or the agent does not know the order.</summary>
    Refused,
}

/// <summary>One entry of the agent's job list (<c>GET /v1/host/jobs</c>). <paramref name="State"/> is the agent's word: running, done, failed, interrupted, accepted; <paramref name="FinishedAt"/> its own time of the end.</summary>
public sealed record AgentJob(string Job, string Action, string State, int? Done, int? Total, string? Error, bool? RebootRequired, bool NeedsRepair, DateTimeOffset? FinishedAt = null);
