using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>What the process list says about a package program on the machine.</summary>
public enum ProgramSight { Running, None, Unknown }

/// <summary>A package program seen in a process list: a name of <see cref="PackagePrograms"/>'s own list, never anything of a command line, and how long it has run when the list says so.</summary>
public sealed record PackageProgram(string Name, int? Minutes);

/// <summary>Looks for apt, dpkg and what they start in a process list. Only a whole list can say that none runs.</summary>
public static class PackagePrograms
{
    /// <summary>The name of a maintainer script of a package: which package it is stands only on its command line.</summary>
    public const string Script = "script";

    private static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "apt", "apt-get", "aptitude", "dpkg", "dpkg-deb", "unattended-upgrade" };

    // what only reads or plays through takes no lock
    private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal) { "-s", "--simulate", "--just-print", "--dry-run", "--no-act" };
    private static readonly HashSet<string> AptReads = new(StringComparer.Ordinal) { "list", "show", "search", "policy" };
    private static readonly HashSet<string> DpkgReads = new(StringComparer.Ordinal)
    {
        "-l", "-s", "-S", "-L", "-p", "--list", "--status", "--search", "--listfiles", "--print-avail", "--audit", "--print-architecture", "--print-foreign-architectures", "--compare-versions", "--get-selections", "--version",
    };

    // what a container's processes hang under: its apt locks its own files, not the machine's
    private static readonly string[] Containers = ["containerd-shim", "docker-containerd", "conmon", "runc", "lxc-start", "lxc-attach", "systemd-nspawn"];

    public static ProgramSight See(HostReading<ProcessInfo> r)
    {
        if (r.Problem != HostProblem.None) return ProgramSight.Unknown;
        if (Find(r) is not null) return ProgramSight.Running;
        return r.Complete ? ProgramSight.None : ProgramSight.Unknown;
    }

    /// <summary>The package program of the machine itself that has run longest, or null.</summary>
    public static PackageProgram? Find(HostReading<ProcessInfo> r)
    {
        if (r.Problem != HostProblem.None) return null;
        var byPid = r.Rows.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        PackageProgram? found = null;
        foreach (var p in r.Rows)
        {
            // a dead entry and a thread of the kernel run nothing
            if (p.State == ProcState.Zombie || p.Pid == 2 || p.ParentPid == 2 || Name(p) is not { } name || InContainer(p, byPid)) continue;
            if (found is null || (p.UptimeMinutes ?? -1) > (found.Minutes ?? -1)) found = new(name, p.UptimeMinutes);
        }
        return found;
    }

    public static async ValueTask<ProgramSight> See(IHostSource hosts, string? person, string hostId) => See(await hosts.Processes(person, hostId));

    // The program itself, not a word somewhere on its command line: the name the kernel keeps (cut after 15 letters), the file that was started, or the script an interpreter runs. A shell's "-c" text is left out: the apt it starts is listed itself.
    private static string? Name(ProcessInfo p)
    {
        var words = p.Command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var started = words.Length > 0 ? words[0] : "";
        var args = 1;
        var interpreter = Base(started) is var first && (first is "sh" or "bash" or "dash" or "perl" || first.StartsWith("python", StringComparison.Ordinal));
        if (interpreter)
        {
            while (args < words.Length && words[args].StartsWith('-') && words[args] != "-c") args++;
            started = args < words.Length && words[args] != "-c" && words[args].Contains('/') ? words[args++] : "";
        }
        if (started.StartsWith("/var/lib/dpkg/info/", StringComparison.Ordinal)) return Script;
        var name = Names.Contains(p.Name) ? p.Name : Names.Contains(Base(started)) ? Base(started) : null;
        return name is null || OnlyReads(name, words.AsSpan(Math.Min(args, words.Length))) ? null : name;
    }

    private static string Base(string word) => word[(word.LastIndexOf('/') + 1)..];

    private static bool OnlyReads(string name, ReadOnlySpan<string> args)
    {
        string? verb = null;
        foreach (var a in args)
        {
            if (name is "apt" or "apt-get" or "aptitude" && Harmless.Contains(a)) return true;
            if (name == "dpkg" && (DpkgReads.Contains(a) || a is "--simulate" or "--dry-run" or "--no-act")) return true;
            if (verb is null && !a.StartsWith('-')) verb = a;
        }
        return name is "apt" or "aptitude" && verb is not null && AptReads.Contains(verb);
    }

    // a way out of the container (nsenter) on the chain keeps it counted: what it starts may be the machine's own
    private static bool InContainer(ProcessInfo p, Dictionary<int, ProcessInfo> byPid)
    {
        var parent = p.ParentPid;
        for (var i = 0; i < 64 && byPid.TryGetValue(parent, out var up) && up.Pid != up.ParentPid; i++, parent = up.ParentPid)
        {
            if (up.Name == "nsenter") return false;
            if (Containers.Any(c => up.Name == c || up.Name.StartsWith(c + "-", StringComparison.Ordinal) || up.Name.StartsWith(c + ":", StringComparison.Ordinal))) return true;
        }
        return false;
    }
}
