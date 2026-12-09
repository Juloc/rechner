using Base.Core;
using Base.Service;

namespace Rechner.Hosts;

/// <summary>The services of one machine, filtered and searched.</summary>
[NoTool("the services page's list; no tool in V1")]
public sealed class ReadServices(IHostSource source) : Service<ServiceQuery, ServiceList>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override Error? Validate(ServiceQuery input)
    {
        var v = new Validator();
        v.OptionalText("host", input.Host, 40);
        v.OptionalText("q", input.Search, 100);
        return v.Error;
    }

    protected override async ValueTask<Result<ServiceList>> Run(Call<ServiceQuery> c)
    {
        var hosts = await source.Hosts();
        var host = MachineChoice.Pick(hosts, c.In.Host);
        var all = await source.Services(host.Id);
        return new ServiceList(new(hosts, host), ServiceRules.Rows(all, ServiceRules.FilterKey(c.In.Filter), (c.In.Search ?? "").Trim()), ServiceRules.Count(all));
    }
}
