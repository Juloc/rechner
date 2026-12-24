using System.Security.Cryptography;
using System.Text;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>What the follower does with an open install.</summary>
public enum RunStep { Wait, Progress, ReadAgain, End }

public readonly record struct Judgement(RunStep Step, string State = "", string Code = "", int Done = 0, int Total = 0, bool? Restart = null, DateTimeOffset? EndedAt = null);

/// <summary>The rules of installing system packages: when it may start and what an agent's job list means for an open row. Pure.</summary>
public static class SystemRunRules
{
    /// <summary>An order without an answer may still be on its way this long; then, when the agent is asked and does not know the job, it was not started.</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(30);

    /// <summary>A job the agent had and does not list this soon after the order may be a slip of the list.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    /// <summary>The agent gives apt one hour: a row open this long will not be answered any more.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(6);

    /// <summary>The reading gives no word of a running apt or dpkg (no lock, and an interrupted job is listed as ended): a package program counts as gone when the machine's reading has not changed for this long.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(10);

    /// <summary>A package program may still run on the machine, so nothing new is ordered: the end of the run is not shown.</summary>
    public static bool MayStillRun(SystemRun? run) => run is { Over: false } && (run.State == RunStates.Unknown || run.State == RunStates.Failed && run.Code == "apt_locked");

    /// <summary>The run ended in a way that left a package program possibly at work: the process list is read before anything new.</summary>
    public static bool WasOpen(SystemRun? run) => run is { State: RunStates.Unknown } or { Over: true } or { Code: "apt_locked" or "repair" };

    /// <summary>Two looks at the process list this far apart that show no package program end the wait early.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(15);

    /// <summary>What of a reading moves while apt is at work: the run's packages that still wait and what is half set up.</summary>
    public static string Fingerprint(SystemRun run, HostUpdates h) =>
        string.Join(",", run.Packages.Select(p => h.Packages.FirstOrDefault(x => x.Name == p.Name) is { } left ? left.Name + "@" + left.Installed : null).Where(x => x is not null))
        + "|" + (h.Broken ? "broken:" + string.Join(",", (h.BrokenNames ?? []).Order(StringComparer.Ordinal)) : "");

    /// <summary>
    /// Whether a reading made after an unknown outcome shows that the run got through: nothing half set up, and none of its packages still waits at another version than the one it was to become. A reading that cannot tell (a problem, old or cut lists)
    /// shows nothing.
    /// </summary>
    public static bool Proven(SystemRun run, HostUpdates h) =>
        h is { Problem: HostProblem.None, Broken: false, AuditUnknown: false, ListsOld: false, Truncated: false }
        && run.Packages.All(p => h.Packages.FirstOrDefault(x => x.Name == p.Name) is not { } left || left.Installed == p.To);

    /// <summary>Why nothing can be installed on this machine now (a code with a text <c>err.sys.*</c>), or null.</summary>
    public static string? Why(HostUpdates h) => h.Problem switch
    {
        HostProblem.None => h.Broken ? h.Unsettled ? "checking" : "broken" : h.ListsOld ? "lists_old" : h.Packages.Count == 0 ? "nothing" : h.Removals > 0 ? "removals" : !Goes(h).Any() ? AllKept : Space(h),
        HostProblem.Offline or HostProblem.NoAgent => "offline",
        HostProblem.NotPermitted => "not_permitted",
        _ => "away",
    };

    /// <summary>Why nothing can be repaired on this machine now, or null when packages are half set up.</summary>
    public static string? WhyNotRepair(HostUpdates h) => h.Problem switch
    {
        HostProblem.None => !h.Broken ? h.AuditUnknown ? "no_audit" : "not_broken" : h.Unsettled ? "checking" : null,
        HostProblem.Offline or HostProblem.NoAgent => "offline",
        HostProblem.NotPermitted => "not_permitted",
        _ => "away",
    };

    /// <summary>Free bytes an install needs on <c>/</c> at least (more when the download is large) and on <c>/boot</c> when a kernel goes in.</summary>
    public const long RootNeeds = 1_000_000_000, BootNeeds = 150_000_000;

    /// <summary>Too little free space, where a reading says how much there is; what is not known refuses nothing.</summary>
    private static string? Space(HostUpdates h)
    {
        var download = Goes(h).Sum(p => (long)p.SizeKb) * 1024;
        if (h.RootFree is { } root && root < Math.Max(RootNeeds, 2 * download)) return "space";
        return h.BootFree is { } boot && boot < BootNeeds && Goes(h).Any(p => p.Kernel) ? "space_boot" : null;
    }

    /// <summary>What "update" posts for a machine when nothing is asked first: what the question would show, and whether an install can start at all.</summary>
    public static InstallOrder Order(HostUpdates h, bool needsReboot) =>
        new(string.Join(',', Goes(h).Select(Seen)), h.Kernel || needsReboot, TouchesContainers(Goes(h)), Why(h) is null);

    /// <summary>What an install of all puts in: everything but what the run holds back.</summary>
    public static IEnumerable<PackageUpdate> Goes(HostUpdates h) => h.Packages.Where(p => !p.Kept);

    /// <summary>A docker or containerd package among them: their services restart, so what runs in containers is away for a moment.</summary>
    public static bool TouchesContainers(IEnumerable<PackageUpdate> packages) =>
        packages.Any(p => p.Name.StartsWith("docker", StringComparison.Ordinal) || p.Name.StartsWith("containerd", StringComparison.Ordinal));

    /// <summary>The short mark of a package and the version it becomes, as the question posts what it showed.</summary>
    public static string Seen(PackageUpdate p) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(p.Name + "\n" + p.New)))[..12];

    /// <summary>Whether the install would be another one than the question showed: a package or target version it did not show, or another word about the restart or docker. Fewer packages is not.</summary>
    public static bool Changed(SystemStart shown, IReadOnlyList<PackageUpdate> packages, bool restart) =>
        restart != shown.Restart || TouchesContainers(packages) != shown.Containers || packages.Any(p => !shown.Shown.Contains(Seen(p)));

    /// <summary>When a run ended: the agent's own time, for Rechner may read the end much later (an update of docker takes it and the link away). A time before the start or after now is not believed.</summary>
    public static DateTimeOffset Ended(SystemRun run, DateTimeOffset? told, DateTimeOffset now) => told is { } at && at >= run.StartedAt.AddMinutes(-1) && at <= now ? (at < run.StartedAt ? run.StartedAt : at) : now;

    /// <summary>Everything that waits would be held back: a press installs nothing, so it is no open update.</summary>
    public const string AllKept = "all_kept";

    public static Judgement Judge(SystemRun run, HostReading<AgentJob> jobs, DateTimeOffset now)
    {
        var age = now - run.StartedAt;
        var tooLong = new Judgement(RunStep.End, RunStates.Unknown, "timeout", run.Done, run.Total);
        // the machine or JulOS cannot be asked now (Rechner or JulOS may be restarting): wait, but not for ever
        if (jobs.Problem != HostProblem.None) return age > Longest ? tooLong : new(RunStep.Wait);
        if (jobs.Rows.FirstOrDefault(j => j.Job == run.Job) is not { } job)
        {
            if (!run.Confirmed) return age > StartGrace ? new(RunStep.End, RunStates.Failed, "not_started", 0, run.Total) : new(RunStep.Wait);
            return age > Grace ? new(RunStep.End, RunStates.Unknown, "lost", run.Done, run.Total) : new(RunStep.Wait);
        }
        var total = job.Total is > 0 ? job.Total.Value : run.Total;
        var done = Math.Clamp(job.Done ?? run.Done, 0, total);
        var judged = job.State switch
        {
            // the agent gave up waiting for its helper: apt may go on
            "failed" when job.Error is "timeout" or "helper_closed" => new(RunStep.End, RunStates.Unknown, "interrupted", done, total),
            "running" => age > Longest ? tooLong : new(RunStep.Progress, Done: done, Total: total),
            "done" => new(RunStep.ReadAgain, Done: total, Total: total, Restart: job.RebootRequired),
            // the lock was held before anything was set up: nothing was changed, and another package program runs
            "failed" when job.Error == "apt_locked" && done == 0 => new(RunStep.End, RunStates.Failed, "apt_locked", done, total),
            // half set up packages may be another apt at work: the verdict waits until the machine is quiet
            "failed" when job.NeedsRepair => new(RunStep.End, RunStates.Unknown, "checking", done, total),
            "failed" => new(RunStep.End, RunStates.Failed, job.Error == "not_permitted" ? "not_permitted" : "failed", done, total, job.RebootRequired),
            "interrupted" => new(RunStep.End, RunStates.Unknown, "interrupted", done, total),
            _ => age > Longest ? tooLong : new(RunStep.Wait),
        };
        return judged with { EndedAt = job.FinishedAt };
    }
}
