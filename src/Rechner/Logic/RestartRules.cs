using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>The rules of a restart (handover plan "Restart of a machine"): which machine gets the row, what the row says from the agent's phase, and how a run ends. Pure.</summary>
public static class RestartRules
{
    /// <summary>A machine that is gone this long after the order is not waited for any more.</summary>
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(15);

    /// <summary>The longest a restart that answers may take, and how long an order nobody knows of is waited for.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(1), NotStartedAfter = TimeSpan.FromMinutes(2), RepairSettles = TimeSpan.FromSeconds(15);

    /// <summary>How long "back again" stands in the list.</summary>
    public static readonly TimeSpan ShowDoneFor = TimeSpan.FromHours(1);

    private const int UsualSeconds = 180;

    private static bool IsProxmox(HostSummary host) => host.Os.StartsWith("Proxmox", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a restart is offered: the machine needs one (or a kernel waits and may be installed), nothing blocks it, its permission file allows it, and none runs. A Proxmox machine never.</summary>
    public static bool Offered(HostSummary host, RestartReading? r) =>
        r is { Problem: HostProblem.None, Blocked: null, CanReboot: true } && !IsProxmox(host) && !RestartPhases.Runs(r.Phase) && (r.Needed || r.KernelWaits && r.CanUpdate);

    /// <summary>Whether the order asks the machine to put the waiting kernel in first: only with the right to install.</summary>
    public static bool InstallsKernel(RestartReading r) => r.KernelWaits && r.CanUpdate;

    public static (string State, string Code)? Judge(RestartRun run, RestartReading? r, HostReading<AgentJob>? jobs, DateTimeOffset now)
    {
        var age = now - run.StartedAt;
        if (r is not { Problem: HostProblem.None }) return age > AwayAfter ? (RestartStates.Failed, "away") : null;
        // a repair has a job of its own at the agent: its phase alone tells
        if (run.IsRepair || r.Job == run.Job)
        {
            if (r.Phase == RestartPhases.Done) return (RestartStates.Done, run.IsRepair ? "repaired" : "ok");
            // right after "Fix" the agent may not have left the old answer yet
            if (r.Phase == RestartPhases.Partial && (!run.IsRepair || age >= RepairSettles)) return (RestartStates.Partial, "partial");
            if (r.Phase == RestartPhases.Failed) return (RestartStates.Failed, Word(r.Code));
        }
        else if (jobs is { Problem: HostProblem.None })
        {
            var mine = jobs.Rows.FirstOrDefault(j => j.Job == run.Job);
            if (mine?.State is "failed" or "interrupted") return (RestartStates.Failed, "failed");
            if (mine is null && !RestartPhases.Runs(r.Phase) && age > NotStartedAfter) return (RestartStates.Failed, "not_started");
        }
        return age > Longest ? (RestartStates.Failed, "timeout") : null;
    }

    // the agent's code goes into the table: a short word only
    private static string Word(string? code) => code is { Length: > 0 and <= 40 } && code.All(c => char.IsAsciiLetterLower(c) || c == '_') ? code : "failed";

    /// <summary>The words (a text key) and the share of a running restart. A machine that cannot be asked while it restarts is starting, not off.</summary>
    public static (string Word, int Percent) Live(RestartRun run, RestartReading? r, DateTimeOffset now)
    {
        var (word, from, to) = r is not { Problem: HostProblem.None } ? ("upd.restart_w_boot", 55, 79)
            : run.IsRepair ? ("upd.restart_w_one", 80, 97)
            : r.Job != run.Job ? (InstallsKernel(r) ? ("upd.restart_w_kernel", 5, 35) : ("upd.restart_w_down", 40, 54))
            : r.Phase switch
            {
                RestartPhases.Installing => ("upd.restart_w_kernel", 5, 35),
                RestartPhases.Returning or RestartPhases.Done or RestartPhases.Partial => ("upd.restart_w_apps", 80, 97),
                _ => ("upd.restart_w_down", 40, 54),
            };
        var share = (int)Math.Clamp((now - run.StartedAt).TotalSeconds * 100 / UsualSeconds, from, to);
        return (word, share);
    }

    /// <summary>The restart row of a machine, or null. <paramref name="run"/> is the newest restart of the machine.</summary>
    public static RestartRow? Row(HostSummary host, RestartReading? r, RestartRun? run, DateTimeOffset now)
    {
        var kernel = r is { } k && (k.KernelWaits || k.NewKernel is { Length: > 0 });
        if (run is { State: RestartStates.Running })
        {
            var (word, percent) = Live(run, r, now);
            return new(host.Id, host.Name, RestartStage.Running, kernel, word, percent, run.IsRepair ? First(r?.Missing) ?? First(r?.Fixed) : null);
        }
        var told = r is { Problem: HostProblem.None } ? r : null;
        var recent = run?.EndedAt is { } ended && now - ended < ShowDoneFor;
        // the agent's word counts over the table's: what was missing may have come back since
        if (run is { State: RestartStates.Partial } && told is { Phase: RestartPhases.Partial, Missing.Count: > 0 })
            return new(host.Id, host.Name, RestartStage.NotOk, kernel, Name: told.Missing[0].Name, Count: told.Missing.Count);
        if (Offered(host, r)) return new(host.Id, host.Name, RestartStage.Need, kernel);
        if (recent && (run!.State == RestartStates.Done || run.State == RestartStates.Partial && told?.Phase == RestartPhases.Done))
        {
            var repaired = run.Code == "repaired";
            var healed = told?.Fixed?.FirstOrDefault(f => f.Code == "address") ?? told?.Fixed?.FirstOrDefault();
            return new(host.Id, host.Name, RestartStage.Done, kernel, Name: healed?.Name, Repaired: repaired);
        }
        return null;
    }

    private static string? First(IReadOnlyList<RestartItem>? items) => items is { Count: > 0 } ? items[0].Name : null;
}
