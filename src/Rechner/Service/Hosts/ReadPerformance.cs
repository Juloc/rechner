using Base.Core;
using Base.Service;

namespace Rechner.Hosts;

/// <param name="Host">The id of a machine (an unknown one is the first that is on).</param>
public sealed record PerformanceQuery(string? Host);

public sealed record PerformanceView(Machines Machines, PerformanceData Data);

/// <summary>The tiles, the cores and the biggest consumers of one machine (live part only in slice 1).</summary>
[NoTool("the performance page's numbers; no tool in V1")]
public sealed class ReadPerformance(IHostSource source) : Service<PerformanceQuery, PerformanceView>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override Error? Validate(PerformanceQuery input)
    {
        var v = new Validator();
        v.OptionalText("host", input.Host, 40);
        return v.Error;
    }

    protected override async ValueTask<Result<PerformanceView>> Run(Call<PerformanceQuery> c)
    {
        var hosts = await source.Hosts();
        var host = MachineChoice.Pick(hosts, c.In.Host);
        var data = await source.Performance(host.Id);
        return new PerformanceView(new(hosts, host), data!);
    }
}
