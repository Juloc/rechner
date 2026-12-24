namespace Rechner.Hosts;

/// <summary>How pressing: at once, soon, or only good to know (no key, no warning).</summary>
public enum NeedLevel { Now, Soon, Note }

/// <summary>What the thing is. The order of the names is the order of the rows of one level.</summary>
public enum NeedKind { Disk, Security, Gone, Heat, Service, Restart, Cpu, Memory, Off }

/// <summary>Where the job of a need stands.</summary>
public enum JobPhase { None, Running, Done, Failed }

/// <summary>A minute of a machine as the history holds it.</summary>
public sealed record Moment(DateTimeOffset At, double Cpu, double Mem, double? Temp, double Net);

/// <summary>A day of one disk of one machine.</summary>
public sealed record DiskDay(string Mount, DateOnly Day, double UsedGb, double TotalGb);

/// <summary>A disk as it is now.</summary>
public sealed record DiskUse(string Mount, double TotalGb, double UsedGb)
{
    public double Percent => TotalGb > 0 ? 100 * UsedGb / TotalGb : 0;
    public double FreeGb => Math.Max(0, TotalGb - UsedGb);
}

/// <summary>
/// What is remembered of one machine: the last hour (<paramref name="Recent"/>, oldest first), when it answered first and last within 7 days, the share of the minutes between those it answered in (0 to 1), and the days of its disks.
/// </summary>
public sealed record MachineHistory(IReadOnlyList<Moment> Recent, DateTimeOffset? FirstSeen, DateTimeOffset? LastSeen, double Share, IReadOnlyList<DiskDay> Days)
{
    public static readonly MachineHistory Empty = new([], null, null, 0, []);
}

/// <summary>What "update" would post: the marks of the packages that go in, the two words of the question, and whether it can start at all.</summary>
public sealed record InstallOrder(string Shown, bool Restart, bool Containers, bool Allowed);

/// <summary>A service that failed.</summary>
public sealed record FailedService(string Name, string? DescriptionKey, string? Description);

/// <summary>Everything the rule needs of one machine.</summary>
public sealed record MachineFacts(HostSummary Host, MachineHistory History, IReadOnlyList<FailedService> Failed, int Packages, int Security, string? TopProcess = null, InstallOrder? Order = null)
{
    /// <summary>Of the packages, and of the security ones among them: what an install holds back (only a restart with the kernel, or nothing, puts them in).</summary>
    public int Kept { get; init; }
    public int KeptSecurity { get; init; }

    /// <summary>The same with what <paramref name="waiting"/> holds back.</summary>
    public MachineFacts Holding(HostUpdates? waiting) =>
        this with { Kept = waiting?.Packages.Count(p => p.Kept) ?? 0, KeptSecurity = waiting?.Packages.Count(p => p.Kept && p.Kind == PackageKind.Security) ?? 0 };
}

/// <summary>A job this app runs for a need of a machine (<paramref name="Subject"/>: the service's name, else empty).</summary>
public sealed record MachineJob(string HostId, NeedKind Kind, string Subject, JobPhase Phase, int Percent = 0);

/// <summary>"Later": the need, how pressing it was and what its value was when it was put off.</summary>
public sealed record LaterMark(string NeedId, NeedLevel Level, double Value, DateTimeOffset Until);

/// <summary>
/// One thing that needs a person. <paramref name="Value"/> is what gets worse (per cent of a disk, degrees, security updates, minutes gone); <paramref name="Number"/> and <paramref name="Total"/> are numbers for its words.
/// </summary>
public sealed record HostNeed(string Id, NeedLevel Level, NeedKind Kind, string HostId, string Host, string Subject, double Value, int Number = 0, int Total = 0, double? Days = null, double FreeGb = 0, string? Note = null)
{
    public JobPhase Job { get; init; }
    public int Percent { get; init; }

    /// <summary>It is finished: it stays a moment with a green sign and counts nowhere.</summary>
    public bool Done => Job == JobPhase.Done;

    /// <summary>It is open: it counts above and in the table.</summary>
    public bool Open => Level != NeedLevel.Note && !Done;
}

/// <summary>The open needs in the order of the page, how many are put off, and the state of each machine.</summary>
public sealed record NeedsResult(IReadOnlyList<HostNeed> Needs, int Later, IReadOnlyDictionary<string, HostState> States)
{
    public int Count(NeedLevel level) => Needs.Count(n => n.Level == level && n.Open);
}
