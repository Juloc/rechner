using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

/// <summary>The live numbers of the pages of the machines: the ONE place where their regions are made, and what their parts share.</summary>
public static class LiveNumbers
{
    /// <summary>The region of a page (named as the page's ticker entry) that asks <paramref name="address"/> when the stream names it.</summary>
    public static LiveRegion Region(string page, string address, params IComponent[] inner) =>
        // TO SWITCH ON after the base lift: add `{ Readings = true }` here (no glow, asks nothing while the page is hidden, asks once when it is visible again)
        new(page, address, HostsTicker.Stream, inner);

    /// <summary>Whether the address names a machine that is not the one shown: not the person's, or gone. A part refuses it, so the page keeps what it has.</summary>
    public static bool OtherMachine(PageContext c, Machines machines) => c.Query("host") is { Length: > 0 } asked && machines.Selected?.Id != asked;
}

/// <summary>What a part answers: the pieces of a region, written as the page writes them.</summary>
public sealed class LivePiece(IReadOnlyList<IComponent> pieces) : IComponent
{
    public void Write(ref Html h)
    {
        foreach (var piece in pieces) piece.Write(ref h);
    }
}
