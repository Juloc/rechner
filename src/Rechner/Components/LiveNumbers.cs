using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

/// <summary>The live numbers of the pages of the machines: the ONE place where their regions are made, and what their parts share.</summary>
public static class LiveNumbers
{
    /// <summary>The region of a page (named as the page's ticker entry) that asks <paramref name="address"/> when the stream names it.</summary>
    public static LiveRegion Region(string page, string address, params IComponent[] inner) =>
        // numbers that change all the time: no glow, nothing asked while the page is hidden, asked once when it is visible again
        new(page, address, HostsTicker.Stream, inner) { Readings = true };

    /// <summary>The machine bar over what a region shows: part of the region, so its facts and its "Live" follow the numbers. Without a list of machines there is no bar.</summary>
    public static IComponent[] Under(Machines machines, string path, bool act, params IComponent[] content) => machines.All.Count > 0 ? [new MachineBar(machines, path, act), .. content] : content;

    /// <summary>A problem that may be gone at the next ask: JulOS or the agent did not answer. Everything else is JulOS's or the agent's answer.</summary>
    public static bool Momentary(HostProblem problem) => problem is HostProblem.Away or HostProblem.Unreadable;

    /// <summary>
    /// Whether a part refuses, so the page keeps what it has: the address names a machine that is not the one shown (not the person's, or gone), or the reading failed for a moment. A machine that is off is not a failure: the part says so.
    /// A failure that lasts (<see cref="HostsTicker.Patience"/>) is answered too, with the page's problem text.
    /// </summary>
    public static bool Keep(PageContext c, HostsTicker ticker, string page, Machines? shown, HostProblem trouble)
    {
        if (shown?.Selected is { } selected && c.Query("host") is { Length: > 0 } asked && selected.Id != asked) return true;
        var view = page + " " + c.Query("host");
        if (Momentary(trouble)) return !ticker.Failing(c.Caller!.UserId, view);
        ticker.Answered(c.Caller!.UserId, view);
        return false;
    }
}

/// <summary>What a part answers: the pieces of a region, written as the page writes them.</summary>
public sealed class LivePiece(IReadOnlyList<IComponent> pieces) : IComponent
{
    public void Write(ref Html h)
    {
        foreach (var piece in pieces) piece.Write(ref h);
    }
}
