using Rechner.Hosts;

using Rechner.Updates;

namespace Rechner.Tests;

/// <summary>What "skip this version" means: which row may be skipped, when a skip still counts, the fingerprint of a package set and which old rows go.</summary>
public sealed class SkipRulesTests
{
    static BoardRow Row(string id, string mark, string state = UpdateStates.Ready, bool broken = false) =>
        new(id, UpdateStates.App, id, "Server", "1.0", mark, null, false, false, state, true, Broken: broken, Mark: mark);

    static readonly Dictionary<string, string> Skipped = new() { ["app:a"] = "1.1" };

    [Fact]
    public void A_skip_holds_for_exactly_its_version_and_a_newer_one_shows_again()
    {
        Assert.True(SkipRules.IsSkipped(Row("app:a", "1.1"), Skipped));
        Assert.False(SkipRules.IsSkipped(Row("app:a", "1.2"), Skipped));
        Assert.False(SkipRules.IsSkipped(Row("app:b", "1.1"), Skipped));
    }

    [Theory]
    [InlineData(UpdateStates.Ready, false, true)]
    [InlineData(UpdateStates.PutBack, false, true)]
    [InlineData(UpdateStates.Failed, false, true)]
    [InlineData(UpdateStates.Failed, true, false)]
    [InlineData(UpdateStates.Running, false, false)]
    [InlineData(UpdateStates.Unknown, false, false)]
    [InlineData(UpdateStates.Done, false, false)]
    public void A_running_an_unclear_and_a_half_set_up_one_stay_in_sight(string state, bool broken, bool may) =>
        Assert.Equal(may, SkipRules.IsSkipped(Row("app:a", "1.1", state, broken), Skipped));

    [Fact]
    public void The_fingerprint_names_the_set_of_packages_and_their_new_versions_in_any_order()
    {
        var one = new PackageUpdate("curl", "8.0", "8.1", PackageKind.Normal, 1, "");
        var two = new PackageUpdate("openssl", "3.0", "3.1", PackageKind.Security, 1, "");
        var mark = SkipRules.Mark([one, two]);
        Assert.Equal(64, mark.Length);
        Assert.Equal(mark, SkipRules.Mark([two, one]));
        Assert.Equal(mark, SkipRules.Mark([one with { Installed = "7.9" }, two]));
        Assert.NotEqual(mark, SkipRules.Mark([one, two with { New = "3.2" }]));
        Assert.NotEqual(mark, SkipRules.Mark([one]));
        Assert.Equal("", SkipRules.Mark([]));
        Assert.False(SkipRules.CanSkip(Row("system:x", "")));
    }

    [Fact]
    public void Skipped_rows_stand_apart_and_an_emptied_group_is_gone()
    {
        var (groups, skipped) = SkipRules.Apply([new BoardGroup("One", null, [Row("app:a", "1.1")]), new BoardGroup("Two", null, [Row("app:b", "1.1"), Row("app:c", "1.1")])], Skipped);
        Assert.Equal(["Two"], groups.Select(g => g.Machine));
        Assert.Equal(["app:a"], skipped.Select(r => r.Id));
    }

    [Fact]
    public void Old_rows_go_when_the_list_names_another_version_or_after_half_a_year_when_it_names_none()
    {
        var now = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var recent = now.AddDays(-1);
        var old = now.AddDays(-181);
        Skip[] skips = [new("app:same", "1", old), new("app:newer", "1", recent), new("app:gone", "1", recent), new("app:long_gone", "1", old)];
        var stale = SkipRules.Stale(skips, new Dictionary<string, string> { ["app:same"] = "1", ["app:newer"] = "2" }, now);
        Assert.Equal(["app:newer", "app:long_gone"], stale);
    }

    [Fact]
    public void The_persons_own_skips_stand_over_those_a_source_holds() =>
        Assert.Equal("2", SkipRules.Merge([new Skip("app:a", "2", DateTimeOffset.MinValue)], new Dictionary<string, string> { ["app:a"] = "1", ["app:b"] = "3" })["app:a"]);
}
