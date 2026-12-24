using Rechner.Hosts;

namespace Rechner.Tests;

/// <summary>Which machine a container runs on, and what a container is left out of.</summary>
public sealed class ContainerRulesTests
{
    static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    static HostSummary Machine(string id, bool container = false, string? boot = null, int startedAgo = 1000, int cpus = 4) =>
        new(id, "Machine " + id, HostState.On, "Debian", "6", cpus, 8, 2, 100, 5, 3, 99, 0, 0, true, [], []) { Container = container, Boot = new(boot, Now.AddSeconds(-startedAgo), "6", cpus, 8_000), Disks = [new DiskUse("/", 100, 96)] };

    static string? Carrier(params HostSummary[] hosts) => ContainerRules.Link(hosts).Single(h => h.Id == "box").CarrierId;

    [Fact]
    public void The_same_boot_mark_names_the_carrier()
    {
        Assert.Equal("a", Carrier(Machine("a", boot: "x", startedAgo: 9000), Machine("box", true, "x"), Machine("b", boot: "y")));
        Assert.Null(Carrier(Machine("a", boot: "y"), Machine("box", true, "x")));                 // both tell: the moment counts no more
    }

    [Fact]
    public void Without_a_mark_the_start_kernel_processors_and_memory_must_agree()
    {
        Assert.Equal("a", Carrier(Machine("a", startedAgo: 1009), Machine("box", true, "x")));
        Assert.Null(Carrier(Machine("a", startedAgo: 1011), Machine("box", true)));
        Assert.Null(Carrier(Machine("a", cpus: 8), Machine("box", true)));
    }

    [Fact]
    public void Two_candidates_or_none_are_none_and_a_container_carries_nothing()
    {
        Assert.Null(Carrier(Machine("a"), Machine("b"), Machine("box", true)));
        Assert.Null(Carrier(Machine("box", true)));
        Assert.Null(Carrier(Machine("a", true, "x"), Machine("box", true, "x")));
    }

    [Fact]
    public void A_container_with_a_carrier_has_no_disk_need_and_no_restart_need()
    {
        var linked = ContainerRules.Link([Machine("a", boot: "x"), Machine("box", true, "x")]);
        var needs = NeedsRules.Evaluate([.. linked.Select(h => new MachineFacts(h, MachineHistory.Empty, [], 0, 0))], [], [], Now).Needs;
        Assert.All(needs, n => Assert.Equal("a", n.HostId));
        Assert.False(linked[1].Counted);
        // alone it counts and says its disk, but has no restart
        var alone = NeedsRules.Evaluate([new MachineFacts(Machine("box", true), MachineHistory.Empty, [], 0, 0)], [], [], Now).Needs;
        Assert.Equal([NeedKind.Disk], alone.Select(n => n.Kind));
    }
}
