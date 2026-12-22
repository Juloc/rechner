namespace Rechner.Updates;

/// <summary>The kind of one note of a version; <see cref="Plain"/> is a line that names none.</summary>
public enum NoteKind { Plain, New, Better, Fixed, Security }

public sealed record Note(NoteKind Kind, string Head, string? Text);

/// <summary>
/// The notes of a version as the door hands them on: strings of the shape <c>kind: Head | Sentence</c> (kind neu, besser, fix, sicher or new, better, fixed, security; head and sentence optional). A string without a known kind is one plain line.
/// At most <see cref="Max"/> notes of <see cref="Length"/> characters each. The result is plain text: the page encodes it when it writes it. Pure.
/// </summary>
public static class NoteRules
{
    public const int Max = 12, Length = 300;

    private static readonly Dictionary<string, NoteKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["neu"] = NoteKind.New, ["new"] = NoteKind.New, ["besser"] = NoteKind.Better, ["better"] = NoteKind.Better,
        ["fix"] = NoteKind.Fixed, ["fixed"] = NoteKind.Fixed, ["sicher"] = NoteKind.Security, ["security"] = NoteKind.Security,
    };

    public static IReadOnlyList<Note> Parse(IReadOnlyList<string>? raw)
    {
        if (raw is null) return [];
        var notes = new List<Note>();
        foreach (var line in raw)
        {
            if (notes.Count == Max) break;
            if (One(line) is { } note) notes.Add(note);
        }
        return notes;
    }

    /// <summary>A line cut to <see cref="Length"/> characters, never through the middle of one.</summary>
    public static string Cut(string line) => line.Length <= Length ? line : line[..(char.IsHighSurrogate(line[Length - 1]) ? Length - 1 : Length)];

    private static Note? One(string line)
    {
        var text = string.Concat(Cut(line).Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (text.Length == 0) return null;
        var colon = text.IndexOf(':');
        if (colon < 0 || !Kinds.TryGetValue(text[..colon].Trim(), out var kind)) return new Note(NoteKind.Plain, text, null);
        var rest = text[(colon + 1)..];
        var bar = rest.IndexOf('|');
        var head = (bar < 0 ? rest : rest[..bar]).Trim();
        var sentence = bar < 0 ? "" : rest[(bar + 1)..].Trim();
        if (head.Length == 0) (head, sentence) = (sentence, "");
        return head.Length == 0 ? null : new Note(kind, head, sentence.Length == 0 ? null : sentence);
    }
}
