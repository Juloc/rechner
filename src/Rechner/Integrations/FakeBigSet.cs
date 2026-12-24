using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>Which made-up set the updates pages show in development: the one of the agreed design, or (setting <c>Fake:Set=big</c>) the big one.</summary>
/// <param name="Moves">The numbers of the machines change every 5 seconds instead of every minute, and a process comes and goes: to look at the live pages with (<c>Fake:Moves</c> = 1).</param>
public sealed record FakeSet(bool Big, bool Moves = false, bool Fleet = false, string? Case = null)
{
    public static FakeSet Of(IConfiguration settings) => new(string.Equals(settings["Fake:Set"], "big", StringComparison.OrdinalIgnoreCase), settings["Fake:Moves"] == "1",
        string.Equals(settings["Fake:Set"], "fleet", StringComparison.OrdinalIgnoreCase), settings["Fake:Case"]);
}

/// <summary>
/// The big made-up set, as a real home server has it, to look at the pages with (docs/DEVELOPMENT.md): 16 apps waiting and 3 skipped, long names, 12 notes on one and none on another, a home server with 120 system packages of which 9 close a security hole,
/// a Windows machine, a machine with old package lists, one that gives no answer and one that is off. Only the updates pages read it.
/// </summary>
internal static class FakeBigSet
{
    public const string Old = "old", Silent = "silent", Off = "off";
    private const long MB = 1_000_000;

    public static IReadOnlyList<HostSummary> Machines(IReadOnlyList<HostSummary> agreed)
    {
        var heim = agreed.First(h => h.Id == FakeHosts.Heim);
        var office = agreed.First(h => h.Id == FakeHosts.Werk) with { Name = "Office PC", Os = "Windows 11" };
        HostSummary Quiet(string id, string name, HostState state, string os) => office with { Id = id, Name = name, State = state, Os = os, Docker = false };
        return [heim, office, Quiet(Old, "Workshop computer under the stairs", HostState.On, "Debian 12"), Quiet(Silent, "Proxmox", HostState.Warn, "Proxmox VE"), Quiet(Off, "Laptop", HostState.Down, "Windows 11")];
    }

    public static IReadOnlyList<HostUpdates> Packages(IReadOnlyList<HostUpdates> agreed, DateTimeOffset now)
    {
        static PackageUpdate P(string n, int i, PackageKind k) => new(n, "1." + i + "-1", "1." + i + "-2+deb13u1", k, 400 + i * 37, k == PackageKind.Security ? "debian-security" : "debian");
        string[] families = ["libreoffice-l10n", "linux-firmware-nonfree", "python3-cryptography", "libgstreamer-plugins-bad1.0", "postgresql-client-common", "gir1.2-javascriptcoregtk", "libavcodec-extra", "texlive-latex-recommended"];
        var heim = Enumerable.Range(1, 120).Select(i => P(families[i % families.Length] + "-" + i, i, i <= 9 ? PackageKind.Security : i == 10 ? PackageKind.Kernel : PackageKind.Normal)).ToList();
        var old = Enumerable.Range(1, 3).Select(i => P("samba-common-bin-" + i, i, PackageKind.Normal)).ToList();
        var office = agreed.First(h => h.HostId == FakeHosts.Werk);
        var read = now.AddHours(-3);
        return
        [
            new(FakeHosts.Heim, "Home server", HostState.On, CopyKind.Btrfs, heim.Count, 9, true, heim, ListsCheckedAt: read),
            office,
            new(Old, "Workshop computer under the stairs", HostState.On, CopyKind.ListOnly, old.Count, 0, false, old, ListsCheckedAt: now.AddDays(-9), ListsOld: true),
            new(Silent, "Proxmox", HostState.Warn, CopyKind.Zfs, 0, 0, false, [], HostProblem.Unreadable),
            new(Off, "Laptop", HostState.Down, CopyKind.Unknown, 0, 0, false, [], HostProblem.Offline),
        ];
    }

    /// <summary>The skipped ones, id to version.</summary>
    public static readonly IReadOnlyDictionary<string, string> Skipped = new Dictionary<string, string> { [FakeUpdates.SkippedId] = FakeUpdates.SkippedVersion, ["app:piano"] = "0.9.0", ["app:cookbook"] = "3.0.0" };

    public static IReadOnlyList<UpdateItem> Items()
    {
        static UpdateItem App(string id, string name, string from, string to, bool security, params string[] notes) =>
            new(id, UpdateStates.App, null, "JulOS", name, from, to, security, true, 40 * MB, UpdateStates.Ready, true, null, notes, 120);
        string[] many = [.. Enumerable.Range(1, 12).Select(i => (i % 4) switch
        {
            0 => "fix: Bug " + i + " fixed | Saving very long entries no longer gets stuck anywhere.",
            1 => "new: Feature " + i + " | Receipts, photos and documents can be attached to one booking together and found again later.",
            2 => "better: Loads faster " + i + " | The overview is there at once even with many thousand entries.",
            _ => "Eine Zeile ohne Art, wie sie ein Projekt manchmal schreibt",
        })];
        return
        [
            new("julos", UpdateStates.Julos, null, "JulOS", "JulOS", "1.0.1", "1.0.2", false, false, 84 * MB, UpdateStates.Ready, true, null, ["fix: 3 Fehler behoben"], 120),
            App("app:finance", "Finance", "2.2.0", "2.3.0", false, many),
            App("app:docker", "Docker app", "1.6.0", "1.6.1", false),
            App("app:files", "Files and photos for the whole family", "4.10.2", "4.11.0-rc.1+build.20261222", true, "security: Shares secured | A link without a password could be guessed."),
            App("app:mail", "Mail", "1.2.1", "1.3.0", false, "new: Rules by sender"),
            App("app:nas", "NAS", "0.9.0", "1.0.0", false, "better: Backups run more quietly"),
            App("app:calendar", "Calendar", "1.4.0", "1.5.0", false, "new: Week view"),
            App("app:health", "Gesundheit", "0.8.3", "0.9.0", false, "fix: Diagramm zeigt wieder alle Werte"),
            App("app:home", "Home", "2.0.0", "2.1.0", true, "security: Sign-in secured"),
            App("app:jularr", "Jularr", "1.8.0", "1.9.0", true, "security: Sign-in secured"),
            App("app:kata", "Kata", "0.3.0", "0.4.0", false, "new: New exercises"),
            App("app:meter", "Meter readings and consumption", "1.1.0", "1.2.0", false, "better: Typing with the thumb"),
            App("app:paper", "Paperwork", "0.5.0", "0.6.0", false, "new: Filing by year"),
            App("app:receipts", "Receipts", "1.0.0", "1.0.1", false, "fix: The camera opens again"),
            App("app:renovate", "Renovating and building", "0.2.0", "0.3.0", false, "new: List of rooms"),
            App("app:school", "School notes", "2.5.0", "2.6.0", false, "new: Timetable"),
            App(FakeUpdates.SkippedId, "Photos", "1.3.0", FakeUpdates.SkippedVersion, false),
            App("app:piano", "Klavier", "0.8.0", "0.9.0", false),
            App("app:cookbook", "Kochbuch", "2.9.0", "3.0.0", false),
            new("agent:" + FakeHosts.Heim, UpdateStates.Agent, FakeHosts.Heim, "Home server", "JulOS agent", "0.14.2", "0.15.0", false, true, 48_000, UpdateStates.Ready, true, null, ["new: Progress step by step"], 30),
            new("agent:" + FakeHosts.Werk, UpdateStates.Agent, FakeHosts.Werk, "Office PC", "JulOS agent", "0.14.2", "0.15.0", false, true, 48_000, UpdateStates.Ready, true, null, null, 30),
        ];
    }
}
