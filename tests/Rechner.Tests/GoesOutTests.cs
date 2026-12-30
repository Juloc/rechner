using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Rechner.Tests;

/// <summary>A write tool that does not say whether it goes out asks every time (TOOL-03), so every write says it.</summary>
public sealed class GoesOutTests
{
    [Fact]
    public async Task Every_write_tool_says_whether_it_goes_out()
    {
        await using var kit = await AppKit.StartAsync(background: false);

        var unsaid = kit.App.Services.GetServices<IService>().Where(s => ToolMarks.IsTool(s.GetType()) && !s.Info.IsRead && s.Info.GoesOut is null).Select(s => s.GetType().Name).Order().ToList();

        Assert.Empty(unsaid);
    }
}
