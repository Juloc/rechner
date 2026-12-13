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

    static ProcessInfo Proc(int pid, int parent, int depth, string name = "proc", string user = "root") =>
        new(pid, parent, depth, name, user, ProcState.Sleep, new(OriginKind.System, ""), 0, 1, 0, 0, 1, null, 0, 0, name, []);

    // 1 > 2 > 3 > 4 (a chain four deep), 10 alone
    static readonly ProcessInfo[] Chain = [Proc(1, 0, 0, "init"), Proc(2, 1, 1, "sshd"), Proc(3, 2, 2, "bash", "anna"), Proc(4, 3, 3, "vim", "anna"), Proc(10, 0, 0, "cron")];

    [Fact]
    public void A_search_that_hits_a_grandchild_keeps_the_rows_above_it_and_nothing_else()
    {
        var tree = ProcessRules.Tree(Chain, "all", "bash");
        Assert.Equal([1, 2, 3], tree.Select(p => p.Pid));
    }

    [Fact]
    public void A_row_deeper_than_two_levels_stands_with_the_children_of_its_first_level_ancestor()
    {
        var map = ProcessRules.Children(Chain);
        Assert.Equal([2], map[1].Select(p => p.Pid));
        Assert.Equal([3, 4], map[2].Select(p => p.Pid));        // the depth-3 row is listed after the row above it
        Assert.False(map.ContainsKey(3));
        Assert.False(map.ContainsKey(10));
    }

    [Fact]
    public void A_row_whose_parent_is_not_in_the_list_is_a_root()
    {
        var rows = new[] { Proc(7, 99, 2, "orphan"), Proc(8, 7, 3, "child") };
        Assert.True(ProcessRules.IsRoot(rows, rows[0]));
        Assert.False(ProcessRules.IsRoot(rows, rows[1]));
        Assert.True(ProcessRules.IsRoot(Chain, Chain[0]));
        Assert.Empty(ProcessRules.Children(rows).Where(e => e.Key == 99));
    }

    [Fact]
    public void The_search_finds_a_name_in_any_case_and_a_user()
    {
        Assert.Equal([2], ProcessRules.Flat(Chain, "all", "SSHD", "pid", false).Select(p => p.Pid));
        Assert.Equal([3, 4], ProcessRules.Flat(Chain, "all", "ANNA", "pid", false).Select(p => p.Pid));
        Assert.Empty(ProcessRules.Flat(Chain, "all", "nobody", "pid", false));
    }

    [Fact]
    public void Failed_services_come_first_and_the_rest_keep_the_order_of_the_machine()
    {
        MachineService S(string name, ServiceState state) => new(name, state, null, null, null, null);
        var all = new[] { S("a", ServiceState.Run), S("b", ServiceState.Fail), S("c", ServiceState.Off), S("d", ServiceState.Fail), S("e", ServiceState.Start) };
        Assert.Equal(["b", "d", "a", "c", "e"], ServiceRules.Rows(all, "all", "").Select(s => s.Name));
        Assert.Equal(["b", "d"], ServiceRules.Rows(all, "failed", "").Select(s => s.Name));
        Assert.Equal(["d"], ServiceRules.Rows(all, "all", "D").Select(s => s.Name));
    }
}
