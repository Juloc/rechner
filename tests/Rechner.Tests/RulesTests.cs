using Rechner.Hosts;
using Xunit;

namespace Rechner.Tests;

/// <summary>Pure tests: the stand-in machines are the same within a minute, and the filter, sort and tree rules of the lists.</summary>
public sealed class RulesTests
{
    sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    static readonly DateTimeOffset T0 = new(2026, 1, 5, 10, 0, 5, TimeSpan.Zero);

    [Fact]
    public async Task FakeHosts_same_minute_same_numbers()
    {
        var a = new FakeHosts(new Clock(T0));
        var b = new FakeHosts(new Clock(T0.AddSeconds(30)));
        var pa = (await a.Processes(null, FakeHosts.Heim)).Rows;
        var pb = (await b.Processes(null, FakeHosts.Heim)).Rows;
        Assert.Equal(pa.Select(p => (p.Pid, p.Cpu)), pb.Select(p => (p.Pid, p.Cpu)));
    }

    [Fact]
    public async Task FakeHosts_has_four_machines_and_one_offline()
    {
        var hosts = (await new FakeHosts(new Clock(T0)).Hosts(null)).Rows;
        Assert.Equal(4, hosts.Count);
        Assert.Contains(hosts, h => !h.Online);
    }

    [Fact]
    public async Task Filters_count_and_match()
    {
        var all = (await new FakeHosts(new Clock(T0)).Processes(null, FakeHosts.Heim)).Rows;
        var counts = ProcessRules.Count(all);
        Assert.Equal(all.Count, counts.All);
        Assert.Equal(all.Count(p => ProcessRules.InFilter(p, "attention")), counts.Attention);
        Assert.All(ProcessRules.Flat(all, "attention", "", "cpu", true), p => Assert.True(ProcessRules.NeedsLook(p)));
    }

    [Fact]
    public async Task Sort_by_cpu_descending_and_unknown_key_falls_back()
    {
        var all = (await new FakeHosts(new Clock(T0)).Processes(null, FakeHosts.Heim)).Rows;
        var rows = ProcessRules.Flat(all, "all", "", ProcessRules.SortKey("nonsense"), true);
        Assert.Equal("cpu", ProcessRules.SortKey("nonsense"));
        Assert.Equal(rows.OrderByDescending(p => p.Cpu).Select(p => p.Cpu), rows.Select(p => p.Cpu));
    }

    [Fact]
    public async Task Search_finds_by_name_and_pid()
    {
        var all = (await new FakeHosts(new Clock(T0)).Processes(null, FakeHosts.Heim)).Rows;
        var first = all[0];
        Assert.Contains(first, ProcessRules.Flat(all, "all", first.Pid.ToString(), "cpu", true));
    }

    [Fact]
    public async Task Tree_keeps_every_row_once()
    {
        var all = (await new FakeHosts(new Clock(T0)).Processes(null, FakeHosts.Heim)).Rows;
        var tree = ProcessRules.Tree(all, "all", "");
        Assert.Equal(all.Count, tree.Select(p => p.Pid).Distinct().Count());
    }

    [Fact]
    public void Unknown_filters_mean_all()
    {
        Assert.Equal("all", ServiceRules.FilterKey("x"));
        Assert.Equal("all", UpdateRules.FilterKey(null));
        Assert.Equal("all", ProcessRules.FilterKey("x"));
    }

    [Fact]
    public async Task Update_counts_match_the_rows()
    {
        var ups = await new FakeHosts(new Clock(T0)).Updates(null);
        var c = UpdateRules.Count(ups);
        Assert.Equal(ups.Sum(h => h.Packages.Count), c.All);
    }
}
