using Rechner.Hosts;
using Xunit;

namespace Rechner.Tests;

/// <summary>The history of the actions (table <c>actions</c>, migration 002) and the rules of an action's input.</summary>
public sealed class ActionTests
{
    [Fact]
    public async Task The_history_is_written_per_person_and_a_person_reads_only_their_own()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var ada = await kit.AddPersonAsync("Ada", "admin");
        var bob = await kit.AddPersonAsync("Bob", "admin");
        await kit.WriteActionAsync(ada.Id, "heim", "Heimserver", ActionKind.Restart, "ssh.service", ActionLog.Ok);
        await kit.WriteActionAsync(ada.Id, "heim", "Heimserver", ActionKind.Reboot, "", "notpermitted");
        await kit.WriteActionAsync(bob.Id, "cubi", "Cubi", ActionKind.Poweroff, "", ActionLog.Ok);

        var mine = await kit.ActionsAsync(ada.Id);
        Assert.Equal(2, mine.Count);
        Assert.All(mine, r => Assert.Equal("heim", r.HostId));
        Assert.Equal(ActionKind.Reboot, mine[0].Kind);                      // the newest first
        Assert.False(mine[0].Ok);
        Assert.Equal("ssh.service", mine[1].Target);
        Assert.True(mine[1].Ok);
        var his = await kit.ActionsAsync(bob.Id);
        Assert.Equal("cubi", Assert.Single(his).HostId);
    }

    [Fact]
    public async Task The_history_keeps_the_last_lines_of_each_person_only()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var ada = await kit.AddPersonAsync("Ada", "admin");
        var bob = await kit.AddPersonAsync("Bob", "admin");
        await kit.WriteActionAsync(bob.Id, "cubi", "Cubi", ActionKind.Reboot, "", ActionLog.Ok);
        for (var i = 0; i < ActionLog.Keep + 3; i++) await kit.WriteActionAsync(ada.Id, "heim", "Heimserver", ActionKind.Reboot, "", ActionLog.Ok);
        Assert.Equal(ActionLog.Keep, (await kit.ActionsAsync(ada.Id, 1000)).Count);
        Assert.Single(await kit.ActionsAsync(bob.Id, 1000));
    }

    [Theory]
    [InlineData("reboot", "heim", null, true)]
    [InlineData("poweroff", "heim", "", true)]
    [InlineData("restart", "heim", "ssh.service", true)]
    [InlineData("start", "heim", "getty@tty1.service", true)]
    [InlineData("restart", "heim", null, false)]            // a service action needs its unit
    [InlineData("restart", "heim", "ssh", false)]           // and a name as systemd writes it
    [InlineData("restart", "heim", "-ssh.service", false)]
    [InlineData("restart", "heim", "a b.service", false)]
    [InlineData("reboot", "heim", "ssh.service", false)]    // a power action has none
    [InlineData("format", "heim", null, false)]             // an unknown kind
    [InlineData("reboot", "", null, false)]
    public void The_input_of_an_action_checks_itself(string what, string host, string? unit, bool ok) =>
        Assert.Equal(ok, new ActionInput(what, host, unit).Check() is null);
}
