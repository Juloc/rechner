using Rechner.Hosts;
using Rechner.Updates;

namespace Rechner;

/// <summary>Which made-up set the updates pages show in development: the one of the agreed design, or (setting <c>Fake:Set=big</c>) the big one.</summary>
public sealed record FakeSet(bool Big)
{
    public static FakeSet Of(IConfiguration settings) => new(string.Equals(settings["Fake:Set"], "big", StringComparison.OrdinalIgnoreCase));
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
        var office = agreed.First(h => h.Id == FakeHosts.Werk) with { Name = "Büro-PC", Os = "Windows 11" };
        HostSummary Quiet(string id, string name, HostState state, string os) => office with { Id = id, Name = name, State = state, Os = os, Docker = false };
        return [heim, office, Quiet(Old, "Werkstatt-Rechner unter der Treppe", HostState.On, "Debian 12"), Quiet(Silent, "Proxmox", HostState.Warn, "Proxmox VE"), Quiet(Off, "Laptop", HostState.Down, "Windows 11")];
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
            new(FakeHosts.Heim, "Heimserver", HostState.On, CopyKind.Btrfs, heim.Count, 9, true, heim, ListsCheckedAt: read),
            office,
            new(Old, "Werkstatt-Rechner unter der Treppe", HostState.On, CopyKind.ListOnly, old.Count, 0, false, old, ListsCheckedAt: now.AddDays(-9), ListsOld: true),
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
            0 => "fix: Fehler " + i + " behoben | Beim Speichern sehr langer Einträge bleibt jetzt nichts mehr hängen.",
            1 => "neu: Funktion " + i + " | Belege, Fotos und Dokumente lassen sich gemeinsam an eine Buchung anhängen und später wieder finden.",
            2 => "besser: Schneller geladen " + i + " | Die Übersicht steht auch mit vielen tausend Einträgen sofort.",
            _ => "Eine Zeile ohne Art, wie sie ein Projekt manchmal schreibt",
        })];
        return
        [
            new("julos", UpdateStates.Julos, null, "JulOS", "JulOS", "1.0.1", "1.0.2", false, false, 84 * MB, UpdateStates.Ready, true, null, ["fix: 3 Fehler behoben"], 120),
            App("app:finance", "Finanzen", "2.2.0", "2.3.0", false, many),
            App("app:docker", "Docker-App", "1.6.0", "1.6.1", false),
            App("app:files", "Dateien und Fotos für die ganze Familie", "4.10.2", "4.11.0-rc.1+build.20261222", true, "sicher: Freigaben abgesichert | Ein Link ohne Kennwort ließ sich erraten."),
            App("app:mail", "Mail", "1.2.1", "1.3.0", false, "neu: Regeln je Absender"),
            App("app:nas", "NAS", "0.9.0", "1.0.0", false, "besser: Sicherungen laufen leiser"),
            App("app:calendar", "Kalender", "1.4.0", "1.5.0", false, "neu: Wochenansicht"),
            App("app:health", "Gesundheit", "0.8.3", "0.9.0", false, "fix: Diagramm zeigt wieder alle Werte"),
            App("app:home", "Zuhause", "2.0.0", "2.1.0", true, "sicher: Anmeldung abgesichert"),
            App("app:jularr", "Jularr", "1.8.0", "1.9.0", true, "sicher: Anmeldung abgesichert"),
            App("app:kata", "Kata", "0.3.0", "0.4.0", false, "neu: Neue Übungen"),
            App("app:meter", "Zählerstände und Verbrauch", "1.1.0", "1.2.0", false, "besser: Eingabe mit dem Daumen"),
            App("app:paper", "Papierkram", "0.5.0", "0.6.0", false, "neu: Ablage nach Jahr"),
            App("app:receipts", "Belege", "1.0.0", "1.0.1", false, "fix: Kamera öffnet wieder"),
            App("app:renovate", "Renovieren und Bauen", "0.2.0", "0.3.0", false, "neu: Raumliste"),
            App("app:school", "Schulnotizen", "2.5.0", "2.6.0", false, "neu: Stundenplan"),
            App(FakeUpdates.SkippedId, "Fotos", "1.3.0", FakeUpdates.SkippedVersion, false),
            App("app:piano", "Klavier", "0.8.0", "0.9.0", false),
            App("app:cookbook", "Kochbuch", "2.9.0", "3.0.0", false),
            new("agent:" + FakeHosts.Heim, UpdateStates.Agent, FakeHosts.Heim, "Heimserver", "JulOS agent", "0.14.2", "0.15.0", false, true, 48_000, UpdateStates.Ready, true, null, ["neu: Fortschritt Schritt für Schritt"], 30),
            new("agent:" + FakeHosts.Werk, UpdateStates.Agent, FakeHosts.Werk, "Büro-PC", "JulOS agent", "0.14.2", "0.15.0", false, true, 48_000, UpdateStates.Ready, true, null, null, 30),
        ];
    }
}
