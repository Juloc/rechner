using Rechner.Updates;

namespace Rechner.Tests;

/// <summary>The notes of a version as a door hands them on (<see cref="NoteRules"/>).</summary>
public sealed class NoteRulesTests
{
    static Note One(string line) => Assert.Single(NoteRules.Parse([line]));

    [Theory]
    [InlineData("neu: Kopf | Ein Satz.", NoteKind.New)]
    [InlineData("new: Kopf | Ein Satz.", NoteKind.New)]
    [InlineData("besser: Kopf | Ein Satz.", NoteKind.Better)]
    [InlineData("better: Kopf | Ein Satz.", NoteKind.Better)]
    [InlineData("fix: Kopf | Ein Satz.", NoteKind.Fixed)]
    [InlineData("fixed: Kopf | Ein Satz.", NoteKind.Fixed)]
    [InlineData("sicher: Kopf | Ein Satz.", NoteKind.Security)]
    [InlineData("Security : Kopf|Ein Satz.", NoteKind.Security)]
    public void A_kind_a_head_and_a_sentence(string line, NoteKind kind) => Assert.Equal(new Note(kind, "Kopf", "Ein Satz."), One(line));

    [Theory]
    [InlineData("fix: Nur ein Kopf", "Nur ein Kopf")]
    [InlineData("fix: | Nur ein Satz", "Nur ein Satz")]
    public void Head_or_sentence_may_be_missing(string line, string head) => Assert.Equal(new Note(NoteKind.Fixed, head, null), One(line));

    [Theory]
    [InlineData("Wake-on-LAN")]
    [InlineData("Achtung: das ändert viel | wirklich")]
    public void A_line_without_a_known_kind_is_one_plain_line(string line) => Assert.Equal(new Note(NoteKind.Plain, line, null), One(line));

    [Fact]
    public void Markup_stays_text_and_control_characters_become_blanks() =>
        Assert.Equal(new Note(NoteKind.New, "<script>alert(1)</script>", "a b"), One("neu: <script>alert(1)</script> | a\nb"));

    [Fact]
    public void Nothing_to_say_is_no_note()
    {
        Assert.Empty(NoteRules.Parse(null));
        Assert.Empty(NoteRules.Parse(["", "  ", "neu:", "fix: | "]));
    }

    [Fact]
    public void At_most_twelve_notes_of_three_hundred_characters()
    {
        Assert.Equal(12, NoteRules.Parse([.. Enumerable.Range(1, 20).Select(i => "neu: " + i)]).Count);
        Assert.Equal(300, One(new string('x', 500)).Head.Length);
        Assert.Equal(299, One(new string('x', 299) + "\U0001F600").Head.Length);     // never half a character
    }
}
