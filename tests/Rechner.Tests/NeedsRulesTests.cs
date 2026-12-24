using Rechner.Hosts;

namespace Rechner.Tests;

/// <summary>The one rule of the first page: every limit both ways, "Later" and when it ends early, and that the lists, the line and the table never disagree.</summary>
public sealed class NeedsRulesTests
{
    static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
    static readonly DateOnly Today = DateOnly.FromDateTime(Now.UtcDateTime);

    static HostSummary Host(string id = "a", bool on = true, double diskUsed = 10, bool reboot = false, HostProblem problem = HostProblem.None) =>
        new(id, "Machine " + id, on ? HostState.On : HostState.Down, "Debian", "6", 4, 8, 2, 100, 100 - diskUsed, 3, 10, 0, 0, reboot, [], [], problem) { Disks = on ? [new DiskUse("/", 100, diskUsed)] : [] };

    static List<Moment> Run(int minutes, double cpu = 10, double mem = 10, double? temp = null) =>
        [.. Enumerable.Range(0, minutes).Select(i => new Moment(Now.AddMinutes(i - minutes + 1), cpu, mem, temp, 0))];

    static MachineFacts Facts(HostSummary? host = null, List<Moment>? recent = null, int security = 0, List<DiskDay>? days = null, List<FailedService>? failed = null, DateTimeOffset? last = null, double share = 0, int seenDays = 6) =>
        new(host ?? Host(), new(recent ?? [], Now.AddDays(-seenDays), last, share, days ?? []), failed ?? [], security, security);

    static NeedsResult Of(params MachineFacts[] machines) => NeedsRules.Evaluate(machines, [], [], Now);

    static HostNeed? One(MachineFacts m, NeedKind kind) => Of(m).Needs.FirstOrDefault(n => n.Kind == kind);

    [Theory]
    [InlineData(89.9, null)]
    [InlineData(90, NeedLevel.Soon)]
    [InlineData(94.9, NeedLevel.Soon)]
    [InlineData(95, NeedLevel.Now)]
    public void A_disk_is_soon_from_90_and_now_from_95(double used, NeedLevel? level) => Assert.Equal(level, One(Facts(Host(diskUsed: used)), NeedKind.Disk)?.Level);

    [Fact]
    public void A_disk_that_is_full_within_7_days_is_now_but_only_with_3_days_of_history()
    {
        List<DiskDay> Days(int span, double perDay) => [.. Enumerable.Range(0, span + 1).Select(i => new DiskDay("/", Today.AddDays(i - span), 70 - perDay * (span - i), 100))];
        Assert.Equal(NeedLevel.Now, One(Facts(Host(diskUsed: 70), days: Days(3, 5)), NeedKind.Disk)?.Level);       // 30 free, 5 a day: 6 days
        Assert.Null(One(Facts(Host(diskUsed: 70), days: Days(2, 5)), NeedKind.Disk));                              // too little history
        Assert.Null(One(Facts(Host(diskUsed: 70), days: Days(3, 4)), NeedKind.Disk));                              // 7.5 days
        Assert.Null(One(Facts(Host(diskUsed: 70), days: Days(3, 0)), NeedKind.Disk));                              // does not grow
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void One_security_update_is_now(int count, bool there) => Assert.Equal(there, One(Facts(security: count), NeedKind.Security)?.Level == NeedLevel.Now);

    [Theory]
    [InlineData(9, 95, false)]
    [InlineData(10, 89, false)]
    [InlineData(10, 90, true)]
    public void A_high_processor_and_memory_count_after_10_minutes(int minutes, double load, bool there)
    {
        Assert.Equal(there, One(Facts(recent: Run(minutes, cpu: load)), NeedKind.Cpu)?.Level == NeedLevel.Soon);
        Assert.Equal(there, One(Facts(recent: Run(minutes, mem: load)), NeedKind.Memory)?.Level == NeedLevel.Soon);
    }

    [Theory]
    [InlineData(4, 95, false)]
    [InlineData(5, 89, false)]
    [InlineData(5, 90, true)]
    public void Too_hot_counts_after_5_minutes(int minutes, double temp, bool there) => Assert.Equal(there, One(Facts(recent: Run(minutes, temp: temp)), NeedKind.Heat)?.Level == NeedLevel.Now);

    [Fact]
    public void A_short_peak_or_an_old_one_is_nothing()
    {
        var peak = Run(30, cpu: 99);
        peak[^1] = peak[^1] with { Cpu = 20 };
        Assert.Null(One(Facts(recent: peak), NeedKind.Cpu));
        Assert.Null(One(Facts(recent: [.. Run(30, cpu: 99).Select(m => m with { At = m.At.AddMinutes(-10) })]), NeedKind.Cpu));
    }

    [Theory]
    [InlineData(4, 0.99, 6, false)]
    [InlineData(5, 0.95, 6, true)]
    [InlineData(5, 0.94, 6, false)]
    [InlineData(5, 0.99, 0, false)]
    public void A_machine_that_almost_always_runs_and_is_gone_for_5_minutes_does_not_answer(int minutes, double share, int days, bool gone)
    {
        var result = Of(Facts(Host(on: false, problem: HostProblem.Offline), last: Now.AddMinutes(-minutes), share: share, seenDays: days));
        Assert.Equal(gone ? NeedKind.Gone : NeedKind.Off, Assert.Single(result.Needs).Kind);
        Assert.Equal(HostState.Down, result.States["a"]);                   // off is off
        Assert.Equal(gone ? 1 : 0, result.Count(NeedLevel.Now));
    }

    [Fact]
    public void A_failed_service_is_now_and_each_one_has_a_row_of_its_own()
    {
        var needs = Of(Facts(failed: [new("rsyslog", null, "logs"), new("smartd", null, null)])).Needs;
        Assert.Equal(["rsyslog", "smartd"], needs.Where(n => n.Kind == NeedKind.Service && n.Level == NeedLevel.Now).Select(n => n.Subject));
        Assert.Equal(2, needs.Select(n => n.Id).Distinct().Count());
        Assert.All(needs, n => Assert.True(n.Id.Length <= 40));
    }

    [Fact]
    public void More_than_two_failed_services_are_one_row_that_comes_back_when_their_number_grows()
    {
        MachineFacts With(params string[] names) => Facts(failed: [.. names.Select(n => new FailedService(n, null, null))]);
        var three = With("a", "b", "c");
        var row = Assert.Single(Of(three).Needs);
        Assert.Equal((NeedKind.Service, "", 3, 3.0), (row.Kind, row.Subject, row.Number, row.Value));
        var mark = new LaterMark(row.Id, row.Level, row.Value, Now.AddHours(1));
        Assert.Empty(NeedsRules.Evaluate([three], [], [mark], Now).Needs);
        Assert.Equal(4, Assert.Single(NeedsRules.Evaluate([With("a", "b", "c", "d")], [], [mark], Now).Needs).Number);
        Assert.Equal(2, Of(With("a", "b")).Needs.Count);
    }

    [Fact]
    public void A_restart_is_soon()
    {
        Assert.Equal(NeedLevel.Soon, One(Facts(Host(reboot: true)), NeedKind.Restart)?.Level);
        Assert.Null(One(Facts(Host()), NeedKind.Restart));
    }

    [Fact]
    public void Lists_table_and_line_agree_for_every_kind_and_mix()
    {
        MachineFacts[] kinds =
        [
            Facts(Host("disk", diskUsed: 97)), Facts(Host("disk2", diskUsed: 91)), Facts(Host("sec"), security: 2), Facts(Host("cpu"), recent: Run(12, cpu: 95)), Facts(Host("mem"), recent: Run(12, mem: 95)),
            Facts(Host("hot"), recent: Run(8, temp: 95)), Facts(Host("svc"), failed: [new("x", null, null)]), Facts(Host("boot", reboot: true)), Facts(Host("off", on: false), last: Now.AddDays(-2)), Facts(Host("fine")),
        ];
        for (var mix = 0; mix < 1 << kinds.Length; mix++)
        {
            var machines = kinds.Where((_, i) => (mix & 1 << i) != 0).ToArray();
            var result = Of(machines);
            foreach (var m in machines.Where(m => m.Host.Online))
                Assert.Equal(result.Needs.Any(n => n.HostId == m.Host.Id && n.Open), result.States[m.Host.Id] == HostState.Warn);
            // the line says "all runs" exactly when no machine of the table is a warning
            Assert.Equal(result.Count(NeedLevel.Now) + result.Count(NeedLevel.Soon) == 0, result.States.Values.All(s => s != HostState.Warn));
        }
    }

    [Theory]
    [InlineData(NeedKind.Disk, 91, 92.9, false)]
    [InlineData(NeedKind.Disk, 91, 93, true)]
    [InlineData(NeedKind.Disk, 91, 90.5, false)]
    [InlineData(NeedKind.Heat, 91, 93, false)]
    [InlineData(NeedKind.Heat, 91, 94, true)]
    [InlineData(NeedKind.Security, 2, 2, false)]
    [InlineData(NeedKind.Security, 2, 3, true)]
    [InlineData(NeedKind.Cpu, 91, 100, false)]
    public void Later_ends_early_only_when_it_gets_clearly_worse(NeedKind kind, double then, double now, bool back)
    {
        var need = new HostNeed("x", NeedLevel.Soon, kind, "a", "A", "", now);
        Assert.Equal(back, NeedsRules.Worse(need, new("x", NeedLevel.Soon, then, Now.AddHours(1))));
    }

    [Fact]
    public void Later_hides_for_its_time_counts_nowhere_and_ends_when_soon_becomes_now()
    {
        var soon = Facts(Host(diskUsed: 91));
        var id = Of(soon).Needs[0].Id;
        LaterMark Mark(DateTimeOffset until) => new(id, NeedLevel.Soon, 91, until);
        var hidden = NeedsRules.Evaluate([soon], [], [Mark(Now.AddHours(1))], Now);
        Assert.Empty(hidden.Needs);
        Assert.Equal(1, hidden.Later);
        Assert.Equal(HostState.On, hidden.States["a"]);
        Assert.Single(NeedsRules.Evaluate([soon], [], [Mark(Now)], Now).Needs);                           // the day is over
        Assert.Single(NeedsRules.Evaluate([Facts(Host(diskUsed: 95))], [], [Mark(Now.AddHours(1))], Now).Needs);
    }

    [Fact]
    public void A_job_keeps_its_row_and_a_finished_one_counts_no_more()
    {
        var running = NeedsRules.Evaluate([Facts()], [new("a", NeedKind.Security, "", JobPhase.Running, 40)], [], Now);
        Assert.Equal(40, Assert.Single(running.Needs).Percent);
        Assert.Equal(HostState.Warn, running.States["a"]);
        var done = NeedsRules.Evaluate([Facts()], [new("a", NeedKind.Security, "", JobPhase.Done)], [], Now);
        Assert.True(Assert.Single(done.Needs).Done);
        Assert.Equal(0, done.Count(NeedLevel.Now));
        Assert.Equal(HostState.On, done.States["a"]);
    }

    static MachineFacts Kernel(bool waits, bool installed = false, int security = 0, int kept = 0, string os = "Debian", bool reboot = false) =>
        Facts(Host(reboot: reboot || installed) with { Os = os, KernelWaits = waits, NewKernel = installed }, security: security) with { Kept = kept, KeptSecurity = kept };

    [Fact]
    public void A_waiting_security_kernel_is_one_need_and_now()
    {
        var need = Assert.Single(Of(Kernel(true, security: 2, kept: 2)).Needs);
        Assert.Equal((NeedKind.Restart, NeedLevel.Now, 1.0), (need.Kind, need.Level, need.Value));
    }

    [Fact]
    public void With_a_normal_security_package_only_that_one_is_the_updates_need()
    {
        var needs = Of(Kernel(true, security: 3, kept: 2)).Needs;
        Assert.Equal([NeedKind.Security, NeedKind.Restart], needs.Select(n => n.Kind));
        Assert.Equal((1, 1), (needs[0].Number, needs[0].Total));
    }

    [Fact]
    public void Held_back_security_packages_without_a_kernel_stay_named()
    {
        var need = Assert.Single(Of(Kernel(false, security: 2, kept: 2)).Needs);
        Assert.Equal((NeedKind.Security, 2), (need.Kind, need.Number));
    }

    [Fact]
    public void An_installed_kernel_is_soon_and_a_waiting_one_brings_later_back()
    {
        var installed = One(Kernel(false, installed: true), NeedKind.Restart)!;
        Assert.Equal((NeedLevel.Soon, 1, 0.0), (installed.Level, installed.Number, installed.Value));
        var mark = new LaterMark(installed.Id, installed.Level, installed.Value, Now.AddHours(1));
        Assert.Empty(NeedsRules.Evaluate([Kernel(false, installed: true)], [], [mark], Now).Needs);
        Assert.Single(NeedsRules.Evaluate([Kernel(true, installed: true)], [], [mark], Now).Needs);
    }

    [Fact]
    public void A_Proxmox_host_only_says_a_restart_it_needs()
    {
        Assert.Null(One(Kernel(true, os: "Proxmox VE"), NeedKind.Restart));
        Assert.Equal(0, One(Kernel(true, os: "Proxmox VE", reboot: true), NeedKind.Restart)!.Value);
    }

    [Theory]
    [InlineData("/", DiskPlace.System, "/")]
    [InlineData("/boot", DiskPlace.Boot, "boot")]
    [InlineData("/boot/efi", DiskPlace.Boot, "efi")]
    [InlineData("/bootstrap", DiskPlace.Other, "bootstrap")]
    [InlineData("/mnt/data/", DiskPlace.Other, "data")]
    public void A_mount_has_its_place_and_name(string mount, DiskPlace place, string name) => Assert.Equal((place, name), (DiskRules.Place(mount), DiskRules.Name(mount)));
}
