using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Small words of the interface (Words): quote marks stuck to what they quote.</summary>
[TestFixture]
public sealed class WordsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Format_WhenAPairOfMessages_ShouldAgreeWithTheCount (0, "fr", "0 alerte")""", () => Format_WhenAPairOfMessages_ShouldAgreeWithTheCount(0, "fr", "0 alerte")),
            ("""Format_WhenAPairOfMessages_ShouldAgreeWithTheCount (1, "fr", "1 alerte")""", () => Format_WhenAPairOfMessages_ShouldAgreeWithTheCount(1, "fr", "1 alerte")),
            ("""Format_WhenAPairOfMessages_ShouldAgreeWithTheCount (3, "fr", "3 alertes")""", () => Format_WhenAPairOfMessages_ShouldAgreeWithTheCount(3, "fr", "3 alertes")),
            ("""Format_WhenAPairOfMessages_ShouldAgreeWithTheCount (0, "en", "0 alerts")""", () => Format_WhenAPairOfMessages_ShouldAgreeWithTheCount(0, "en", "0 alerts")),
            ("""Format_WhenAPairOfMessages_ShouldAgreeWithTheCount (1, "en", "1 alert")""", () => Format_WhenAPairOfMessages_ShouldAgreeWithTheCount(1, "en", "1 alert")),
            ("TightQuotes_WhenATextQuotesAName_ShouldGlueTheQuotesWithNoBreakSpaces", TightQuotes_WhenATextQuotesAName_ShouldGlueTheQuotesWithNoBreakSpaces),
            ("""Failure_ShouldSeparateLikeTheLanguage ("fr", "Réglage refusé ; délai dépassé")""", () => Failure_ShouldSeparateLikeTheLanguage("fr", "Réglage refusé ; délai dépassé")),
            ("""Failure_ShouldSeparateLikeTheLanguage ("en", "Réglage refusé; délai dépassé")""", () => Failure_ShouldSeparateLikeTheLanguage("en", "Réglage refusé; délai dépassé")),
            ("Failure_WhenNoDetails_ShouldGiveTheReasonAlone", Failure_WhenNoDetails_ShouldGiveTheReasonAlone));

        // <summary>Rule: 0 is singular in French ("0 alerte"), plural in English ("0 alerts").</summary>
        void Format_WhenAPairOfMessages_ShouldAgreeWithTheCount(long count, string language, string expected)
        {
            using var _ = new LanguageScope(language);
            Assert.That(Words.Format(count, language == "fr" ? "{0} alerte" : "{0} alert", language == "fr" ? "{0} alertes" : "{0} alerts"),
                Is.EqualTo(expected));
        }

        // <summary>"Add to" window: the opening « stayed alone at the end of the line, the name on the next line.</summary>
        void TightQuotes_WhenATextQuotesAName_ShouldGlueTheQuotesWithNoBreakSpaces()
        {
            Assert.That(Words.TightQuotes("Le reste de « backup nightly » ne change pas"),
                Is.EqualTo("Le reste de « backup nightly » ne change pas"));
        }

        // <summary>Detail of a failure in the log: ";" with a space in French, without a space in English.</summary>
        void Failure_ShouldSeparateLikeTheLanguage(string language, string expected) =>
            Assert.That(LanguageScope.Render(language, () => Words.Failure("Réglage refusé", "délai dépassé")), Is.EqualTo(expected));

        void Failure_WhenNoDetails_ShouldGiveTheReasonAlone() => Assert.That(Words.Failure("", "délai dépassé"), Is.EqualTo("délai dépassé"));
    }
}
