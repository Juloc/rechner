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

    /// <summary>Whether a restart is offered: the machine needs one (or a kernel waits and may be installed), nothing blocks it, its permission file allows it, and none runs. A Proxmox machine never.</summary>
    public static bool Offered(HostSummary host, RestartReading? r) =>
        r is { Problem: HostProblem.None, Blocked: null, CanReboot: true } && !host.Proxmox && !host.Container && !RestartPhases.Runs(r.Phase) && (r.Needed || r.KernelWaits && r.CanUpdate);

    /// <summary>Whether the order asks the machine to put the waiting kernel in first: only with the right to install.</summary>
    public static bool InstallsKernel(RestartReading r) => r.KernelWaits && r.CanUpdate;

    public static (string State, string Code)? Judge(RestartRun run, RestartReading? r, HostReading<AgentJob>? jobs, DateTimeOffset now)
    {
        var age = now - run.StartedAt;
        if (r is not { Problem: HostProblem.None }) return age > AwayAfter ? (RestartStates.Failed, "away") : null;
        // a repair has a job of its own at the agent: its phase alone tells
        if (run.IsRepair || r.Job == run.Job)
        {
            if (r.Phase == RestartPhases.Done) return (RestartStates.Done, r.Code == NotChecked ? NotChecked : run.IsRepair ? "repaired" : "ok");
            // right after "Fix" the agent may not have left the old answer yet
            if (!run.IsRepair || age >= RepairSettles)
            {
                // a failed upgrade that knocked containers over ends like a partial one: they can be started again
                if (r.Phase == RestartPhases.Failed) return r.Missing is { Count: > 0 } ? (RestartStates.Partial, Word(r.Code)) : (RestartStates.Failed, Word(r.Code));
                if (r.Phase == RestartPhases.Partial) return (RestartStates.Partial, "partial");
                // the agent's note is gone: there is nothing left to wait for, and nothing to call done
                if (run.IsRepair && r.Phase == RestartPhases.Idle) return (RestartStates.Partial, "partial");
            }
        }
        else if (jobs is { Problem: HostProblem.None })
        {
            var mine = jobs.Rows.FirstOrDefault(j => j.Job == run.Job);
            if (mine?.State is "failed" or "interrupted") return (RestartStates.Failed, "failed");
            if (mine is null && !RestartPhases.Runs(r.Phase) && age > NotStartedAfter) return (RestartStates.Failed, "not_started");
        }
        return age > Longest ? (RestartStates.Failed, "timeout") : null;
    }

    private const string NotChecked = "not_checked", NotPermitted = "not_permitted";

    private static readonly HashSet<string> Reasons = new(StringComparer.Ordinal) { "docker_unavailable", "too_many", "would_remove", "dpkg_broken", "apt_locked", "busy", "no_restart", "note_failed", "away", "not_permitted" };

    /// <summary>The key of the few words that say why a restart did not work; null for a code without words.</summary>
    public static string? Reason(string? code) => code is not null && Reasons.Contains(code) ? "upd.restart_why_" + code : null;

    /// <summary>"Fix" starts containers: without the agent's right to do so it cannot help.</summary>
    public static bool Fixable(IReadOnlyList<RestartItem>? missing) => missing?.Any(m => m.Code != NotPermitted) == true;

    // the agent's code goes into the table: a short word only
    public static string Word(string? code) => code is { Length: > 0 and <= 40 } && code.All(c => char.IsAsciiLetterLower(c) || c == '_') ? code : "failed";

    /// <summary>The words (a text key) and the share of a running restart. A machine that cannot be asked while it restarts is starting, not off.</summary>
    public static (string Word, int Percent) Live(RestartRun run, RestartReading? r, DateTimeOffset now)
    {
        // without a kernel to put in the bar starts at the front too
        var down = now - run.StartedAt < TimeSpan.FromSeconds(15) ? 5 : 40;
        var (word, from, to) = r is not { Problem: HostProblem.None } ? ("upd.restart_w_boot", 55, 79)
            : run.IsRepair ? ("upd.restart_w_one", 80, 97)
            : r.Job != run.Job ? (InstallsKernel(r) ? ("upd.restart_w_kernel", 5, 35) : ("upd.restart_w_down", down, 54))
            : r.Phase switch
            {
                RestartPhases.Installing => ("upd.restart_w_kernel", 5, 35),
                RestartPhases.Returning or RestartPhases.Done or RestartPhases.Partial => ("upd.restart_w_apps", 80, 97),
                _ => ("upd.restart_w_down", down, 54),
            };
        var share = (int)Math.Clamp((now - run.StartedAt).TotalSeconds * 100 / UsualSeconds, from, to);
        return (word, share);
    }

    /// <summary>The restart row of a machine, or null (a Proxmox host has one only while it needs a restart). <paramref name="run"/> is the newest restart of the machine.</summary>
    public static RestartRow? Row(HostSummary host, RestartReading? r, RestartRun? run, DateTimeOffset now)
    {
        // a Proxmox host has no restart with a kernel at the agent: what it needs is the plain restart of the machine
        if (host.Proxmox) return host.Online && host.NeedsReboot ? new(host.Id, host.Name, RestartStage.Need, host.NewKernel, Offered: true) { Plain = true } : null;
        if (host.Container) return null;
        var kernel = r is { } k && (k.KernelWaits || k.NewKernel is { Length: > 0 });
        if (run is { State: RestartStates.Running })
        {
            var (word, percent) = Live(run, r, now);
            return new(host.Id, host.Name, RestartStage.Running, kernel, word, percent, run.IsRepair ? First(r?.Missing) ?? First(r?.Fixed) : null);
        }
        var told = r is { Problem: HostProblem.None } ? r : null;
        var recent = run?.EndedAt is { } ended && now - ended < ShowDoneFor;
        // the agent's word counts over the table's: what was missing may have come back since
        var missing = told is { Phase: RestartPhases.Partial or RestartPhases.Failed, Missing.Count: > 0 } ? told.Missing : null;
        if (missing is not null && (run is { State: RestartStates.Partial } || run is { State: RestartStates.Failed } && told!.Job == run.Job))
            return new(host.Id, host.Name, RestartStage.NotOk, kernel, Name: Short(missing[0].Name), Count: missing.Count, Fixable: Fixable(missing));
        var offered = Offered(host, r);
        // said for a while instead of falling back to "restart needed" without a word
        if (recent && run!.State == RestartStates.Failed) return new(host.Id, host.Name, RestartStage.Failed, kernel, Reason: Reason(run.Code), Offered: offered && run.Code != NotPermitted);
        if (offered) return new(host.Id, host.Name, RestartStage.Need, kernel, Offered: true) { Waits = r!.KernelWaits };
        if (recent && (run!.State == RestartStates.Done || run.State == RestartStates.Partial && told?.Phase == RestartPhases.Done))
        {
            // one that only had to be started is no news; one that was stuck is, and after "Fix" the one it was pressed for
            var repaired = run.Code == "repaired";
            var healed = told?.Fixed?.FirstOrDefault(f => f.Code == "address") ?? (repaired ? told?.Fixed?.FirstOrDefault() : null);
            return new(host.Id, host.Name, RestartStage.Done, kernel, Name: healed is null ? null : Short(healed.Name), Repaired: repaired, NotChecked: run.Code == NotChecked || told?.Code == NotChecked);
        }
        return null;
    }

    private static string? First(IReadOnlyList<RestartItem>? items) => items is { Count: > 0 } ? Short(items[0].Name) : null;

    /// <summary>A container's name as a person knows it: compose writes "caddy-caddy-1", the app is "caddy". The number at the end goes, and a service named like its project is said once.</summary>
    public static string Short(string name)
    {
        var parts = name.Split('-');
        if (parts.Length > 1 && parts[^1].Length is 1 or 2 && parts[^1].All(char.IsAsciiDigit)) parts = parts[..^1];
        if (parts.Length > 1 && parts.Length % 2 == 0 && parts[..(parts.Length / 2)].SequenceEqual(parts[(parts.Length / 2)..])) parts = parts[..(parts.Length / 2)];
        return string.Join('-', parts);
    }
}
