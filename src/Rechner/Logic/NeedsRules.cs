using System.Security.Cryptography;
using System.Text;

namespace Rechner.Hosts;

/// <summary>
/// The one rule of the first page (handover plan "Rechner Übersicht C"): the needs of all machines, their state and the state line all come from here, so they can never disagree. Pure: time and history come in as values.
/// A machine that is off is off; one that is on is a warning exactly when an open need (now or soon) names it.
/// </summary>
public static class NeedsRules
{
    public const double DiskNowPercent = 95, DiskSoonPercent = 90, FullWithinDays = 7, LoadPercent = 90, HotCelsius = 90, AlmostAlways = 0.95;
    public static readonly TimeSpan LoadFor = TimeSpan.FromMinutes(10), HotFor = TimeSpan.FromMinutes(5), GoneAfter = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan TrendFrom = TimeSpan.FromDays(3), Trend = TimeSpan.FromDays(14), Seen = TimeSpan.FromDays(7), SeenAtLeast = TimeSpan.FromDays(1), LaterFor = TimeSpan.FromHours(24);

    /// <summary>A need's id: the same between two loads, short enough for the page (40 characters).</summary>
    public static string Id(NeedKind kind, string hostId, string subject = "") =>
        kind.ToString().ToLowerInvariant() + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hostId + "\n" + subject)))[..16];

    /// <summary>A value that got clearly worse since "Later" brings the need back before its time.</summary>
    public static bool Worse(HostNeed need, LaterMark mark) => need.Level < mark.Level || need.Kind switch
    {
        NeedKind.Disk => need.Value - mark.Value >= 2,
        NeedKind.Heat => need.Value - mark.Value >= 3,
        NeedKind.Security or NeedKind.Service => need.Value - mark.Value >= 1,      // of services only the row of many has a number
        NeedKind.Restart => need.Value - mark.Value >= 1,                           // from "installed" to "waits": 0 to 1
        _ => false,
    };

    /// <summary>
    /// How long the newest run of values has been at or above <paramref name="limit"/>, with its mean: null when it is shorter than <paramref name="atLeast"/> or not of now. A minute without a reading does not break it, two do.
    /// </summary>
    public static (int Minutes, double Mean)? Sustained(IReadOnlyList<Moment> recent, DateTimeOffset now, Func<Moment, double?> pick, double limit, TimeSpan atLeast)
    {
        var run = new List<Moment>();
        var at = now;
        foreach (var m in recent.OrderByDescending(m => m.At))
        {
            if (at - m.At > TimeSpan.FromMinutes(run.Count == 0 ? 3 : 2) || pick(m) is not { } v || v < limit) break;
            run.Add(m);
            at = m.At;
        }
        if (run.Count == 0) return null;
        var minutes = (int)Math.Round((run[0].At - run[^1].At).TotalMinutes) + 1;
        return minutes >= (int)atLeast.TotalMinutes ? (minutes, run.Average(m => pick(m)!.Value)) : null;
    }

    /// <summary>In how many days a disk is full at the pace of the last days; null without <see cref="TrendFrom"/> of history or without growth.</summary>
    public static double? DaysLeft(IReadOnlyList<DiskDay> days, DiskUse disk, DateOnly today)
    {
        var rows = days.Where(d => d.Mount == disk.Mount && today.DayNumber - d.Day.DayNumber <= Trend.TotalDays).OrderBy(d => d.Day).ToList();
        if (rows.Count < 2) return null;
        var span = rows[^1].Day.DayNumber - rows[0].Day.DayNumber;
        if (span < TrendFrom.TotalDays) return null;
        var perDay = (rows[^1].UsedGb - rows[0].UsedGb) / span;
        return perDay <= 0 ? null : disk.FreeGb / perDay;
    }

    public static NeedsResult Evaluate(IReadOnlyList<MachineFacts> machines, IReadOnlyList<MachineJob> jobs, IReadOnlyList<LaterMark> later, DateTimeOffset now)
    {
        var shown = new List<(int Machine, HostNeed Need)>();
        var put = 0;
        var states = new Dictionary<string, HostState>(StringComparer.Ordinal);
        for (var i = 0; i < machines.Count; i++)
        {
            var m = machines[i];
            var mine = new List<HostNeed>();
            var found = Of(m, now).ToList();
            var own = jobs.Where(j => j.HostId == m.Host.Id && j.Phase != JobPhase.None).ToList();
            // a job keeps its row while it runs and a moment after, also when the reading no longer asks for it
            foreach (var job in own)
                if (!found.Any(n => Matches(n, job))) found.Add(Kept(m, job));
            foreach (var need in found)
            {
                var job = own.FirstOrDefault(j => Matches(need, j));
                var one = job is null ? need : need with { Job = job.Phase, Percent = job.Percent };
                // a job that runs or has just ended is never hidden
                if (job is null or { Phase: JobPhase.Failed } && later.FirstOrDefault(l => l.NeedId == one.Id && l.Until > now) is { } mark && !Worse(one, mark)) { if (one.Level != NeedLevel.Note) put++; continue; }
                mine.Add(one);
            }
            states[m.Host.Id] = !m.Host.Online ? HostState.Down : mine.Any(n => n.Open) ? HostState.Warn : HostState.On;
            shown.AddRange(mine.Select(n => (i, n)));
        }
        return new([.. shown.OrderBy(n => n.Need.Level).ThenBy(n => n.Need.Kind).ThenBy(n => n.Machine).Select(n => n.Need)], put, states);
    }

    /// <summary>More failed services than this on one machine are one row.</summary>
    public const int SingleServices = 2;

    private static bool Matches(HostNeed need, MachineJob job) => need.Kind == job.Kind && (job.Kind != NeedKind.Service || need.Subject == job.Subject);

    private static HostNeed Kept(MachineFacts m, MachineJob job)
    {
        var restart = job.Kind == NeedKind.Restart;
        var security = restart ? 0 : m.Security - m.KeptSecurity;
        return new(Id(job.Kind, m.Host.Id, job.Subject), restart ? NeedLevel.Soon : NeedLevel.Now, job.Kind, m.Host.Id, m.Host.Name, job.Subject, security, security, m.Packages - m.Kept);
    }

    private static IEnumerable<HostNeed> Of(MachineFacts m, DateTimeOffset now)
    {
        var h = m.Host;
        HostNeed Make(NeedKind kind, NeedLevel level, string subject, double value, int number = 0, int total = 0, double? days = null, double free = 0, string? note = null) =>
            new(Id(kind, h.Id, subject), level, kind, h.Id, h.Name, subject, value, number, total, days, free, note);

        if (!h.Online)
        {
            var away = m.History.LastSeen is { } seen ? now - seen : (TimeSpan?)null;
            var usual = away is { } a && a >= GoneAfter && a <= Seen && m.History.Share >= AlmostAlways && m.History.FirstSeen is { } first && m.History.LastSeen - first >= SeenAtLeast;
            yield return usual
                ? Make(NeedKind.Gone, NeedLevel.Now, "", away!.Value.TotalMinutes, (int)away.Value.TotalMinutes)
                : Make(NeedKind.Off, NeedLevel.Note, "", 0, away is { } b ? (int)b.TotalMinutes : -1);
            yield break;
        }
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        foreach (var disk in h.Counted ? h.Disks : [])
        {
            var days = DaysLeft(m.History.Days, disk, today);
            var full = disk.Percent >= DiskNowPercent || days <= FullWithinDays;
            if (full || disk.Percent >= DiskSoonPercent)
                yield return Make(NeedKind.Disk, full ? NeedLevel.Now : NeedLevel.Soon, disk.Mount, disk.Percent, days: days, free: disk.FreeGb);
        }
        // a kernel that waits brings everything that is held back with the restart: here only what goes in without one. Without a kernel nothing else names what is held back, so it is counted (its page says why it stays)
        var waits = h.KernelWaits && !h.Proxmox && !h.Container;
        if ((waits ? m.Security - m.KeptSecurity : m.Security) is var goes and > 0) yield return Make(NeedKind.Security, NeedLevel.Now, "", goes, goes, waits ? m.Packages - m.Kept : m.Packages);
        if (m.Failed.Count > SingleServices)
            yield return Make(NeedKind.Service, NeedLevel.Now, "", m.Failed.Count, m.Failed.Count, note: string.Join(", ", m.Failed.Take(3).Select(s => s.Name)) + (m.Failed.Count > 3 ? " …" : ""));
        else
            foreach (var service in m.Failed)
                yield return Make(NeedKind.Service, NeedLevel.Now, service.Name, 0, note: service.Description ?? service.DescriptionKey);
        if (h.Counted && Sustained(m.History.Recent, now, x => x.Temp, HotCelsius, HotFor) is { } hot) yield return Make(NeedKind.Heat, NeedLevel.Now, "", hot.Mean, (int)Math.Round(hot.Mean));
        // one need for a kernel that waits and one that is installed; Value 1 while it waits, Number 1 when it is installed. A Proxmox host has no restart with a kernel: it only says what is in already
        if ((waits || h.NeedsReboot) && !h.Container) yield return Make(NeedKind.Restart, waits && m.KeptSecurity > 0 ? NeedLevel.Now : NeedLevel.Soon, "", waits ? 1 : 0, waits ? 0 : h.NewKernel ? 1 : 0);
        if (h.Counted && Sustained(m.History.Recent, now, x => x.Cpu, LoadPercent, LoadFor) is { } cpu) yield return Make(NeedKind.Cpu, NeedLevel.Soon, "", cpu.Mean, (int)Math.Round(cpu.Mean), cpu.Minutes, note: m.TopProcess);
        if (h.Counted && Sustained(m.History.Recent, now, x => x.Mem, LoadPercent, LoadFor) is { } mem) yield return Make(NeedKind.Memory, NeedLevel.Soon, "", mem.Mean, (int)Math.Round(mem.Mean), mem.Minutes);
    }
}
