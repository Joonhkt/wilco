using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class TextRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest (null, null)", () => NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest(null, null)),
            ("""NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest ("", null)""", () => NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest("", null)),
            ("""NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest ("   ", null)""", () => NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest("   ", null)),
            ("""NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest ("  vmbr0 ", "vmbr0")""", () => NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest("  vmbr0 ", "vmbr0")),
            ("""Capitalize_ShouldUpperTheFirstLetterOnly ("en marche", "En marche")""", () => Capitalize_ShouldUpperTheFirstLetterOnly("en marche", "En marche")),
            ("""Capitalize_ShouldUpperTheFirstLetterOnly ("", "")""", () => Capitalize_ShouldUpperTheFirstLetterOnly("", "")),
            ("""Capitalize_ShouldUpperTheFirstLetterOnly ("éteinte", "Éteinte")""", () => Capitalize_ShouldUpperTheFirstLetterOnly("éteinte", "Éteinte")),
            ("""FirstName_ShouldGiveTheFirstWord ("Marc Dupuis", "Marc")""", () => FirstName_ShouldGiveTheFirstWord("Marc Dupuis", "Marc")),
            ("""FirstName_ShouldGiveTheFirstWord ("  Karim  Benali", "Karim")""", () => FirstName_ShouldGiveTheFirstWord("  Karim  Benali", "Karim")),
            ("""FirstName_ShouldGiveTheFirstWord ("admin", "admin")""", () => FirstName_ShouldGiveTheFirstWord("admin", "admin")),
            ("""FirstName_ShouldGiveTheFirstWord ("", "")""", () => FirstName_ShouldGiveTheFirstWord("", "")));

        void NullIfBlank_ShouldGiveNullForAnEmptyFieldAndTrimTheRest(string? value, string? expected) =>
            Assert.That(TextRules.NullIfBlank(value), Is.EqualTo(expected));

        void Capitalize_ShouldUpperTheFirstLetterOnly(string text, string expected) =>
            Assert.That(TextRules.Capitalize(text), Is.EqualTo(expected));

        void FirstName_ShouldGiveTheFirstWord(string name, string expected) =>
            Assert.That(TextRules.FirstName(name), Is.EqualTo(expected));
    }

    [Test]
    public void Storable_WhenTheTextCarriesANulOrALoneSurrogate_ShouldReplaceThemOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TextRules.Storable("ad\0min"), Is.EqualTo("ad\uFFFDmin"));
            Assert.That(TextRules.Storable("a\uD83D"), Is.EqualTo("a\uFFFD"), "demi-paire coupée en fin");
            Assert.That(TextRules.Storable("\uDE00b"), Is.EqualTo("\uFFFDb"), "seconde moitié seule");
            Assert.That(TextRules.Storable("ok \uD83D\uDE00"), Is.EqualTo("ok \uD83D\uDE00"), "paire complète gardée");
            Assert.That(TextRules.Storable(null), Is.Null);
        });
    }

    [Test]
    public void Cut_WhenTheCutFallsInsideAPair_ShouldLeaveThePairOut() =>
        Assert.Multiple(() =>
        {
            Assert.That(TextRules.Cut("ab\uD83D\uDE00cd", 3), Is.EqualTo("ab"));
            Assert.That(TextRules.CutOrNull("ab\uD83D\uDE00cd", 4), Is.EqualTo("ab\uD83D\uDE00"));
        });

    [Test]
    public void SafeCut_WhenTheCutFallsInsideAPair_ShouldKeepThePairWhole() =>
        Assert.Multiple(() =>
        {
            Assert.That(TextRules.SafeCut("ab\uD83D\uDE00", 3), Is.EqualTo(2));
            Assert.That(TextRules.SafeCut("abcd", 3), Is.EqualTo(3));
            Assert.That(Wilco.Api.Data.JobRows.Truncate("ab\uD83D\uDE00cd", 4), Is.EqualTo("ab…"), "jamais une demi-paire avant « … »");
        });
}
