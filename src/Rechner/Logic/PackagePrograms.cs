using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>What the process list says about a package program on the machine.</summary>
public enum ProgramSight { Running, None, Unknown }

/// <summary>Looks for apt, dpkg and what they start in a process list. Only a whole list can say that none runs.</summary>
public static class PackagePrograms
{
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "apt", "apt-get", "aptitude", "dpkg", "dpkg-deb", "unattended-upgrade" };

    public static ProgramSight See(HostReading<ProcessInfo> r)
    {
        if (r.Problem != HostProblem.None) return ProgramSight.Unknown;
        if (r.Rows.Any(Works)) return ProgramSight.Running;
        return r.Complete ? ProgramSight.None : ProgramSight.Unknown;
    }

    // the kernel cuts a name after 15 letters, so the words of the command line count too; the shutdown helper of unattended-upgrades waits all the time and is not named
    private static bool Works(ProcessInfo p) =>
        Names.Contains(p.Name) || p.Command.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3)
            .Any(word => word.StartsWith("/var/lib/dpkg/info/", StringComparison.Ordinal) || Names.Contains(word[(word.LastIndexOf('/') + 1)..]));

    public static async ValueTask<ProgramSight> See(IHostSource hosts, string? person, string hostId) => See(await hosts.Processes(person, hostId));
}
