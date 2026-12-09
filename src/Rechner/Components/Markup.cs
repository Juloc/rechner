using Base.Ui;

namespace Rechner;

/// <summary>Writes into the page.</summary>
public delegate void WriteTo(ref Html h);

// stopgap: belongs in base (CODE-07). A piece of markup written by a function, for a cell or a part that is a few lines: the base's own parts of this kind are internal.
public sealed class Markup(WriteTo write) : IComponent
{
    public void Write(ref Html h) => write(ref h);
}
