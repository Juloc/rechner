using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>What the follower does with an open install.</summary>
public enum RunStep { Wait, Progress, ReadAgain, End }

public readonly record struct Judgement(RunStep Step, string State = "", string Code = "", int Done = 0, int Total = 0, bool? Restart = null);

/// <summary>The rules of installing system packages: when it may start and what an agent's job list means for an open row. Pure.</summary>
public static class SystemRunRules
{
    /// <summary>A job the agent does not list this soon after the order may still be on its way.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    /// <summary>The agent gives apt one hour: a row open this long will not be answered any more.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(6);

    /// <summary>Why nothing can be installed on this machine now (a code with a text <c>err.sys.*</c>), or null.</summary>
    public static string? Why(HostUpdates h) => h.Problem switch
    {
        HostProblem.None => h.ListsOld ? "lists_old" : h.Packages.Count == 0 ? "nothing" : h.Broken ? "broken" : null,
        HostProblem.Offline or HostProblem.NoAgent => "offline",
        HostProblem.NotPermitted => "not_permitted",
        _ => "away",
    };

    /// <summary>A docker or containerd package among them: their services restart, so what runs in containers is away for a moment.</summary>
    public static bool TouchesContainers(IEnumerable<PackageUpdate> packages) =>
        packages.Any(p => p.Name.StartsWith("docker", StringComparison.Ordinal) || p.Name.StartsWith("containerd", StringComparison.Ordinal));

    public static Judgement Judge(SystemRun run, HostReading<AgentJob> jobs, DateTimeOffset now)
    {
        var age = now - run.StartedAt;
        var tooLong = new Judgement(RunStep.End, RunStates.Unknown, "timeout", run.Done, run.Total);
        // the machine or JulOS cannot be asked now (Rechner or JulOS may be restarting): wait, but not for ever
        if (jobs.Problem != HostProblem.None) return age > Longest ? tooLong : new(RunStep.Wait);
        if (jobs.Rows.FirstOrDefault(j => j.Job == run.Job) is not { } job)
            return age > Grace ? new(RunStep.End, RunStates.Unknown, "lost", run.Done, run.Total) : new(RunStep.Wait);
        var total = job.Total is > 0 ? job.Total.Value : run.Total;
        var done = Math.Clamp(job.Done ?? run.Done, 0, total);
        return job.State switch
        {
            "running" => age > Longest ? tooLong : new(RunStep.Progress, Done: done, Total: total),
            "done" => new(RunStep.ReadAgain, Done: total, Total: total, Restart: job.RebootRequired),
            "failed" => new(RunStep.End, RunStates.Failed, job.NeedsRepair ? "repair" : job.Error == "not_permitted" ? "not_permitted" : "failed", done, total, job.RebootRequired),
            "interrupted" => new(RunStep.End, RunStates.Unknown, "interrupted", done, total),
            _ => age > Longest ? tooLong : new(RunStep.Wait),
        };
    }
}
