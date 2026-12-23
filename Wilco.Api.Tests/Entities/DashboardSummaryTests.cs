using System.Globalization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DashboardSummaryTests
{
    private static readonly DateTimeOffset _At = new(2026, 11, 1, 14, 32, 0, TimeSpan.Zero);

    private static string In(string culture, int total, int reachable, int critical, int warnings, int failures)
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            return DashboardSummary.Sentence(_At, total, reachable, critical, warnings, failures);
        }
        finally
        {
            CultureInfo.CurrentUICulture = saved;
        }
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Sentence_WhenFrench_ShouldWriteDatedSentence", Sentence_WhenFrench_ShouldWriteDatedSentence),
            ("Sentence_WhenFrenchSingular_ShouldAgree", Sentence_WhenFrenchSingular_ShouldAgree),
            ("Sentence_WhenEnglish_ShouldWriteDatedSentence", Sentence_WhenEnglish_ShouldWriteDatedSentence));

        void Sentence_WhenFrench_ShouldWriteDatedSentence() =>
            Assert.That(In("fr-FR", 3, 3, 0, 1, 2),
                Is.EqualTo("14:32 : 3 datacenters sur 3 répondent, 0 critique, 1 alerte, 2 échecs en 24 h"));

        void Sentence_WhenFrenchSingular_ShouldAgree() =>
            Assert.That(In("fr-FR", 3, 1, 1, 0, 1),
                Is.EqualTo("14:32 : 1 datacenter sur 3 répond, 1 critique, 0 alerte, 1 échec en 24 h"));

        void Sentence_WhenEnglish_ShouldWriteDatedSentence() =>
            Assert.That(In("en-GB", 3, 3, 0, 1, 2),
                Is.EqualTo("14:32: 3 of 3 datacenters responding, 0 critical, 1 alert, 2 failures in 24 h"));
    }
}
