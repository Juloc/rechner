using Base.Ui;
using Base.Core;

namespace Rechner.Updates;

/// <summary>The base's notes of one update (<see cref="UpdateNotes"/>) from what the door handed on (<see cref="NoteRules"/>): the popover of a row, the card of a detail page. Null when there is nothing to say; system packages have no notes.</summary>
public static class NotesView
{
    public static UpdateNotes? Of(ref Html h, Words w, BoardRow row, string title)
    {
        if (row.Kind == BoardRow.System) return null;
        var notes = NoteRules.Parse(row.Notes);
        if (notes.Count == 0) return null;
        string? date = null;
        if (row.NotesDate is { } day)
        {
            Span<char> b = stackalloc char[Format.BufferSize];
            date = new string(b[..Format.ShortDate(b, day, DateOnly.FromDateTime(h.Context.Now.UtcDateTime), h.Texts.Format)]);
        }
        return new UpdateNotes(title, [.. notes.Select(n => new UpdateNoteLine(Kind(n.Kind), n.Head, n.Text))])
        {
            Date = date, ImageHref = BoardView.Picture(row.Id), Symbol = BoardView.Symbol(row.Kind),
        };
    }

    private static UpdateNoteKind Kind(NoteKind kind) => kind switch
    {
        NoteKind.New => UpdateNoteKind.New, NoteKind.Better => UpdateNoteKind.Better, NoteKind.Fixed => UpdateNoteKind.Fixed, NoteKind.Security => UpdateNoteKind.Security, _ => UpdateNoteKind.Plain,
    };
}
