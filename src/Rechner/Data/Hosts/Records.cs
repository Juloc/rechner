namespace Rechner.Hosts;

/// <summary>
/// Why a page cannot show what it is for, in the order of how much it takes away. The first four are about JulOS and take the whole page (<see cref="Machines.Problem"/> is set and there is no machine); the next ones are about one machine
/// (<see cref="HostSummary.Problem"/>); <see cref="TooOld"/> and <see cref="Unreadable"/> are about one kind of reading of a machine. Each has the texts <c>problem.&lt;word&gt;</c> and <c>problem.&lt;word&gt;_text</c> in both languages.
/// </summary>
public enum HostProblem
{
    None,
    /// <summary>No connection to JulOS (or none with the rights hosts and agent) in a production installation.</summary>
    NoJulos,
    /// <summary>JulOS answered, but the person has no machine.</summary>
    NoHosts,
    /// <summary>JulOS does not know the person (the sign-in did not come through JulOS) or the person is blocked there.</summary>
    NoPerson,
    /// <summary>JulOS refused the key, or the agent refused the request (its permission file).</summary>
    NotPermitted,
    /// <summary>JulOS does not answer, or answers something that is no answer.</summary>
    Away,
    /// <summary>The machine has no agent.</summary>
    NoAgent,
    /// <summary>The agent is not connected now.</summary>
    Offline,
    /// <summary>The agent does not know the path: it is older than 0.14.0.</summary>
    TooOld,
    /// <summary>The agent answered with an error or nothing usable for this reading.</summary>
    Unreadable,
}

/// <summary>What a source tells of one reading: the rows and, when they could not be read, why (the rows are empty then).</summary>
public sealed record HostReading<T>(IReadOnlyList<T> Rows, HostProblem Problem = HostProblem.None, bool Complete = false)
{
    public static HostReading<T> Of(IReadOnlyList<T> rows, bool complete = false) => new(rows, Complete: complete);
    public static HostReading<T> Failed(HostProblem problem) => new([], problem);
}

/// <summary>How a machine is doing as a whole: answering, answering but worth a look, or off.</summary>
public enum HostState { On, Warn, Down }

/// <summary>The state of a process as the machine tells it.</summary>
public enum ProcState { Run, Sleep, Hang, Zombie, Ended }

/// <summary>Where a process belongs to: the system itself, a service, a container, a person's session or a schedule. <c>Name</c> of <see cref="ProcessInfo.Origin"/> is the data (the service's name).</summary>
public enum OriginKind { System, Service, Container, User, Schedule }

public sealed record Origin(OriginKind Kind, string Name);

/// <summary>The start of the kernel a machine runs on: its mark (when the agent tells it), its moment, its version, and the processors and memory it sees.</summary>
public sealed record MachineBoot(string? BootId, DateTimeOffset Started, string Kernel, int Cpus, long MemBytes);

/// <summary>What the machine bar and the overview know of one machine. Sizes in gigabytes, shares in per cent; the two series are the last values of the live minute (oldest first).</summary>
public sealed record HostSummary(
    string Id, string Name, HostState State, string Os, string Kernel, int Cores,
    double MemTotalGb, double MemUsedGb, double DiskTotalGb, double DiskFreeGb, int UptimeDays,
    double Cpu, int UpdatesOpen, int UpdatesSecurity, bool NeedsReboot,
    IReadOnlyList<double> CpuSeries, IReadOnlyList<double> MemSeries, HostProblem Problem = HostProblem.None, bool Docker = false)
{
    public bool Online => State != HostState.Down;
    /// <summary>Every disk of the machine (the first is the one of the root); the numbers above are its first.</summary>
    public IReadOnlyList<DiskUse> Disks { get; init; } = [];
    public double NetIn { get; init; }
    public double NetOut { get; init; }
    /// <summary>Whether it can be shut down from here, as far as the machine says it itself (<see cref="ShutdownRules"/>); not told: locked.</summary>
    public ShutdownLock Shutdown { get; init; } = ShutdownLock.Unclear;
    /// <summary>A new kernel waits for the restart.</summary>
    public bool NewKernel { get; init; }
    /// <summary>A new kernel is among the waiting packages: it is not installed yet, the restart of the updates page puts it in first.</summary>
    public bool KernelWaits { get; init; }
    /// <summary>A Proxmox host: other machines run on it, and it has no restart with a kernel.</summary>
    public bool Proxmox => SaysProxmox || Os.StartsWith("Proxmox", StringComparison.OrdinalIgnoreCase);
    /// <summary>The agent's own word: a real host's system says "Debian GNU/Linux".</summary>
    public bool SaysProxmox { get; init; }
    /// <summary>It is a container: it is never restarted or shut down from here.</summary>
    public bool Container { get; init; }
    /// <summary>What tells which machine a container runs on.</summary>
    public MachineBoot? Boot { get; init; }
    /// <summary>The machine of the same list a container runs on, when that is on and clear (<see cref="ContainerRules"/>), and its name.</summary>
    public string? CarrierId { get; init; }
    public string? Carrier { get; init; }
    /// <summary>It counts in the numbers over the table: a container whose carrier is there is a part of that one.</summary>
    public bool Counted => !(Container && CarrierId is not null);
    public double MemPercent => MemTotalGb > 0 ? 100 * MemUsedGb / MemTotalGb : 0;
    public double DiskPercent => DiskTotalGb > 0 ? 100 * (DiskTotalGb - DiskFreeGb) / DiskTotalGb : 0;
}

/// <summary>What a tile of the performance page measures.</summary>
public enum Metric { Cpu, Memory, Disk, Network, Temperature }

/// <summary>One tile of the performance page: what, which device (data), the value now, a second and third value for the line under it, and the last values.</summary>
public sealed record PerfTile(string Id, Metric Metric, string? Device, double Value, double A, double B, bool Warn, IReadOnlyList<double> Series);

/// <summary>How the value of a <see cref="Fact"/> is said.</summary>
public enum FactKind { Percent, Ghz, Count, Gb, Mbs, Celsius, Rpm, Triple, Days, MemPair }

/// <summary>One fact of the big view of a tile: the key of its label, its number(s) and how they are said.</summary>
public sealed record Fact(string Key, FactKind Kind, double A, double B = 0, double C = 0, bool Big = false);

public sealed record CoreLoad(int Index, double Percent, IReadOnlyList<double> Series);

public sealed record Consumer(string Name, int Pid, double Cpu);

/// <summary>Everything the performance page shows of one machine.</summary>
public sealed record PerformanceData(HostSummary Host, IReadOnlyList<PerfTile> Tiles, IReadOnlyList<CoreLoad> Cores, IReadOnlyList<Consumer> Top, IReadOnlyDictionary<string, IReadOnlyList<Fact>> Facts);

public sealed record ProcessInfo(
    int Pid, int ParentPid, int Depth, string Name, string User, ProcState State, Origin Origin,
    double Cpu, int RamMb, double DiskReadMb, double DiskWriteMb, int Threads, int? UptimeMinutes,
    int OpenFiles, int Nice, string Command, IReadOnlyList<double> CpuSeries);

public enum ServiceState { Run, Fail, Off, Start }

/// <summary>A service of the machine. <c>DescriptionKey</c> is a text of the app (the made-up machines); a real machine will tell its own description as <c>Description</c> (data).</summary>
public sealed record MachineService(string Name, ServiceState State, bool? OnBoot, int? UptimeMinutes, int? RamMb, string? DescriptionKey, string? Description = null);

public enum PackageKind { Normal, Security, Kernel }

/// <param name="Kernel">It is a kernel; a kernel that closes a security hole has <see cref="PackageKind.Security"/> and this.</param>
/// <param name="Kept">The run holds it back: it does not go in.</param>
public sealed record PackageUpdate(string Name, string Installed, string New, PackageKind Kind, int SizeKb, string Source, bool Kernel = false, bool Kept = false);

/// <summary>How a copy before an update is made on a machine: a snapshot of the file system, none possible (the list of packages is saved instead), or not known (the machine is off).</summary>
public enum CopyKind { Btrfs, Zfs, ListOnly, Unknown }

/// <param name="ListsCheckedAt">When the machine's package lists were last refreshed, as its agent says.</param>
/// <param name="ListsOld">The lists are older than <see cref="HostUpdates.OldAfter"/> (or the agent cannot say when): no packages then does not mean up to date.</param>
/// <param name="ListsTold">The agent says something about the age of its lists at all (an older one does not).</param>
/// <param name="ListsAge">How old the lists were when they were read; null when the agent cannot say.</param>
/// <param name="Removals">How many packages the run would remove; 0 on a machine known not to be Proxmox (its run removes nothing). The agent gives a count, no names.</param>
/// <param name="RootFree">Free bytes on <c>/</c>; null when no reading says.</param>
/// <param name="BootFree">Free bytes on <c>/boot</c> when it is a disk of its own; else null.</param>
/// <param name="BrokenNames">The half set up packages, as far as the agent names them.</param>
/// <param name="Truncated">The agent cut its package list: what it leaves out proves nothing.</param>
/// <param name="Unsettled">Half set up, but not yet quiet long enough to say so: a package program may be at work.</param>
/// <param name="AuditUnknown">The agent cannot say whether something is half set up (an older one never can): an empty <paramref name="Broken"/> then means nothing.</param>
/// <param name="Guests">Other machines run on this one (a Proxmox host): its restart takes all of them away.</param>
/// <param name="Broken">Packages are half set up (an install that stopped): nothing more is installed until they are repaired.</param>
public sealed record HostUpdates(string HostId, string Name, HostState State, CopyKind Copy, int Open, int Security, bool Kernel, IReadOnlyList<PackageUpdate> Packages, HostProblem Problem = HostProblem.None,
    DateTimeOffset? ListsCheckedAt = null, bool ListsOld = false, bool ListsTold = false, TimeSpan? ListsAge = null, bool Broken = false, int Removals = 0, long? RootFree = null, long? BootFree = null,
    IReadOnlyList<string>? BrokenNames = null, bool Truncated = false, bool Unsettled = false, bool AuditUnknown = false, bool Guests = false)
{
    public static readonly TimeSpan OldAfter = TimeSpan.FromDays(2);
    /// <summary>Older lists (or of unknown age) are refreshed by the daily refresh.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(24);
}

/// <summary>The four numbers over the table and their curves (the last hour in places of five minutes; the disks by month).</summary>
public sealed record OverviewNumbers(IReadOnlyList<NumberCurve> Cpu, IReadOnlyList<NumberCurve> Ram, IReadOnlyList<NumberCurve> Disk, IReadOnlyList<NumberCurve> Net)
{
    public static readonly OverviewNumbers Empty = new([], [], [], []);
}

/// <summary>A place of a curve: the moment it stands for and its value.</summary>
public sealed record NumberCurve(DateTimeOffset At, double Value);

/// <summary>What the first page shows: the machines with the state the rule gave them, the needs, how many are put off and the numbers.</summary>
public sealed record OverviewData(IReadOnlyList<MachineFacts> Machines, NeedsResult Needs, OverviewNumbers Numbers, HostProblem Problem = HostProblem.None)
{
    /// <summary>JulOS as a person opens it (https, no slash at the end), where a machine is added, named, paired and removed; null when the machines do not come from a JulOS with such an address.</summary>
    public string? Site { get; init; }

    /// <summary>A job runs or has just ended: the page asks more often.</summary>
    public bool Busy { get; init; }

    /// <summary>The problem of one machine that may be gone at the next ask.</summary>
    public IEnumerable<HostSummary> Hosts => Machines.Select(m => m.Host);
}

/// <summary>
/// One reading of a machine for the history: the minute it stands for (UTC, whole minute), how many minutes the row covers (1 = one minute, 5 = a folded row), the loads in per cent, the rates in MB/s, and the temperature when the machine has a sensor.
/// Disk and network are the machine's total.
/// </summary>
public sealed record Sample(string HostId, DateTimeOffset Minute, int Step, double Cpu, double Mem, double DiskRead, double DiskWrite, double NetIn, double NetOut, double? Temp);
