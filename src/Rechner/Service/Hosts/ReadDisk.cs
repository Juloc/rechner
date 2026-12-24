using Base.Core;
using Base.Service;

namespace Rechner.Hosts;

/// <summary>A disk of a machine, told by where it is mounted.</summary>
public sealed record DiskRef(string HostId, string Mount);

/// <param name="Index">Its place among the disks of the machine: the tile of the performance page.</param>
/// <param name="Proxmox">Other machines run on this one, so their disks may lie here.</param>
public sealed record DiskView(string HostName, DiskUse Disk, int Index, bool Proxmox = false);

/// <summary>One disk of a machine of the person's own list, for the window that explains it.</summary>
[NoTool("the window of one disk; no tool in V1")]
public sealed class ReadDisk(IHostSource hosts, IHubPerson people) : Service<DiskRef, DiskView>
{
    public override ServiceInfo Info => new(Op.Read, RechnerPermissions.Read);

    protected override async ValueTask<Result<DiskView>> Run(Call<DiskRef> c)
    {
        var person = await people.Sub(c.Caller.UserId, c.Sql, c.Ct);
        var read = await hosts.Hosts(person);
        if (read.Rows.FirstOrDefault(h => h.Id == c.In.HostId) is not { } machine) return Error.NotFound();
        for (var i = 0; i < machine.Disks.Count; i++)
            if (machine.Disks[i].Mount == c.In.Mount) return new DiskView(machine.Name, machine.Disks[i], i, machine.Proxmox);
        return Error.NotFound();
    }
}
