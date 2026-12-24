namespace Rechner.Hosts;

/// <summary>
/// What the machine bar needs on every page: the machines, and the one the page is about (null on the pages of all machines and when there is no machine). <paramref name="Problem"/> is why the page cannot show its content:
/// JulOS (no machine at all), the selected machine (no agent, off) or its reading (agent too old); <see cref="HostProblem.None"/> when all is well.
/// </summary>
public sealed record Machines(IReadOnlyList<HostSummary> All, HostSummary? Selected, HostProblem Problem = HostProblem.None)
{
    public bool Failed => Problem != HostProblem.None;
}

/// <param name="Host">The id of a machine; an unknown or missing one is the first machine that is on.</param>
/// <param name="Filter">One of <see cref="ProcessRules.Filters"/>.</param>
/// <param name="Sort">One of <see cref="ProcessRules.SortKeys"/>.</param>
/// <param name="Panel">The process whose panel the address asks for (without script), as <see cref="ProcessRef"/> packs it; its machine wins over <c>Host</c>.</param>
/// <param name="Order">The token of the open view whose rows keep their places (<see cref="ProcessOrders"/>); null sorts as asked.</param>
public sealed record ProcessQuery(string? Host, string? Filter, string? Search, string? Sort, bool Descending, bool Tree, Guid? Panel = null, string? Order = null, bool Alone = false);

public sealed record ProcessCounts(int All, int Mine, int System, int Container, int Attention);

/// <summary>The rows are the flat list in the asked order, or (a tree) the matching rows with the rows above them in depth-first order. <c>Panel</c> is the process the address asked for and the name of its parent.</summary>
public sealed record ProcessList(Machines Machines, IReadOnlyList<ProcessInfo> Rows, ProcessCounts Counts, ProcessInfo? Panel, string? PanelParent);

/// <param name="Id">A process of a machine as the address says it: <see cref="ProcessRef"/>.</param>
public sealed record ProcessDetail(HostSummary Host, ProcessInfo Process, string? Parent);

/// <param name="Alone">The view shows this one machine only: no other machine's agent is asked, and nothing is read when the machine is not <c>Host</c>.</param>
public sealed record ServiceQuery(string? Host, string? Filter, string? Search, bool Alone = false);

public sealed record ServiceCounts(int All, int Running, int Failed, int Off);

public sealed record ServiceList(Machines Machines, IReadOnlyList<MachineService> Rows, ServiceCounts Counts);

public sealed record UpdateCounts(int All, int Security, int Kernel, int Normal);

/// <summary>A process of a machine in an address: the position of the machine in the list and the pid, packed in one GUID because the table's side panel names its rows by GUID.</summary>
public static class ProcessRef
{
    public static Guid Of(int hostIndex, int pid) => new(pid, (short)hostIndex, 0x7000, 0x80, 0, 0, 0, 0, 0, 0, 1);

    public static bool TryParse(Guid id, out int hostIndex, out int pid)
    {
        Span<byte> b = stackalloc byte[16];
        id.TryWriteBytes(b);
        pid = BitConverter.ToInt32(b[..4]);
        hostIndex = BitConverter.ToInt16(b.Slice(4, 2));
        return b[15] == 1 && pid > 0 && hostIndex >= 0;
    }

    /// <summary>The id of the row of a process that has ended: another one than while it ran, so the page takes its old row out whole (its tick and marks with it), and one that opens no panel.</summary>
    public static Guid Ended(int hostIndex, int pid) => new(pid, (short)hostIndex, 0x7000, 0x80, 0, 0, 0, 0, 0, 0, 2);
}
