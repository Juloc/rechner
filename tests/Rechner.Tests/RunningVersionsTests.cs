using Rechner.Updates;

namespace Rechner.Tests;

/// <summary>What really runs counts, not the store's note: an app that was rolled out past the store must never be offered a step back.</summary>
public sealed class RunningVersionsTests
{
    static UpdateItem Item(string id, string from, string to, string state = UpdateStates.Ready) => new(id, UpdateStates.App, null, "JulOS", id, from, to, false, true, null, state, true, null);

    static IReadOnlyList<UpdateItem> Check(UpdateItem item, params (string Project, string Image)[] containers) => RunningVersions.Check([item], [.. containers.Select(c => new HostContainer(c.Project, c.Image))]);

    [Fact]
    public void A_step_back_is_left_out() =>
        Assert.Empty(Check(Item("app:pages", "0.2.1", "1.0.0"), ("pages", "ghcr.io/example/pages:1.0.1-dev.4"), ("pages", "postgres:18")));

    [Fact]
    public void The_same_version_is_left_out() => Assert.Empty(Check(Item("app:mail", "0.1.0-dev.13", "0.1.0-dev.14"), ("mail", "ghcr.io/example/mail:0.1.0-dev.14")));

    [Fact]
    public void A_newer_one_says_the_version_that_runs() =>
        Assert.Equal(("0.4.0-dev.3", false, true), Said(Assert.Single(Check(Item("app:remote", "0.3.0", "0.4.0"), ("remote", "ghcr.io/example/remote:0.4.0-dev.3")))));

    static (string?, bool, bool) Said(UpdateItem i) => (i.From, i.Startable, i.ByHand);

    [Fact]
    public void An_image_with_a_fingerprint_an_other_project_or_two_versions_say_nothing()
    {
        var item = Item("app:mail", "1.0.0", "1.1.0");
        Assert.Same(item, Assert.Single(Check(item, ("mail", "ghcr.io/example/mail@sha256:abcdef"), ("mail", "b076cc232816"))));
        Assert.Same(item, Assert.Single(Check(item, ("other", "ghcr.io/example/mail:2.0.0"))));
        Assert.Same(item, Assert.Single(Check(item, ("mail", "ghcr.io/example/mail:2.0.0"), ("mail", "ghcr.io/example/mail:1.0.0"))));
        Assert.Same(item, Assert.Single(Check(item, ("mail", "ghcr.io/example/mail:latest"))));
    }

    [Fact]
    public void One_that_runs_or_is_done_and_an_agent_stay()
    {
        Assert.Single(Check(Item("app:mail", "1.0.0", "1.1.0", UpdateStates.Running), ("mail", "ghcr.io/example/mail:1.1.0")));
        Assert.Single(Check(Item("app:mail", "1.0.0", "1.1.0", UpdateStates.Done), ("mail", "ghcr.io/example/mail:1.1.0")));
        Assert.Single(Check(Item("agent:1", "0.9.0", "0.15.0"), ("agent", "ghcr.io/example/agent:9.9.9")));
    }

    [Theory]
    [InlineData("1.0.0", "1.0.1-dev.4", -1)]
    [InlineData("1.0.1", "1.0.1-dev.4", 1)]
    [InlineData("0.1.0-dev.10", "0.1.0-dev.9", 1)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("v2.0.0", "1.99.99", 1)]
    [InlineData("latest", "1.0.0", null)]
    [InlineData(null, "1.0.0", null)]
    public void Two_versions(string? a, string? b, int? order) => Assert.Equal(order, RunningVersions.Compare(a, b));
}
