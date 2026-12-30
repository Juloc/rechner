using Base.Data;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Rechner.Tests;

/// <summary>A person whose access ends (C-32) has no machines here any more: their JulOS person is not asked for them. Every value is made up.</summary>
public sealed class AccessEndingTests
{
    [Fact]
    public async Task No_machine_is_asked_for_a_person_whose_access_does_not_hold()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (person, _) = await kit.AddPersonAsync("anna", "member");
        var data = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        var ct = TestContext.Current.CancellationToken;
        await data.ExecAsync("update users set hub_sub = 'sub-anna' where id = $1", ct, person);
        var people = new HubPeople(data, TimeProvider.System);
        Assert.Equal("sub-anna", await people.SubOwn(person, ct));

        await data.ExecAsync("update users set hub_ended_at = now() where id = $1", ct, person);

        var after = new HubPeople(data, TimeProvider.System);          // what is kept is kept a minute
        Assert.Null(await after.SubOwn(person, ct));
        Assert.Empty(await after.Users(ct));
    }
}
