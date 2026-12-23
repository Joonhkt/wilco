using Entities.Localization;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Translated texts (network method, access commands, agreements, schedules in English): a simple fix, one test each.</summary>
[TestFixture]
public sealed class TranslatedTextsRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MethodInLanguage_WhenReadInFrenchAndShownInEnglish_ShouldGiveTheMethodInEnglish", MethodInLanguage_WhenReadInFrenchAndShownInEnglish_ShouldGiveTheMethodInEnglish),
            ("SignInCardMarkup_WhenCountingLocalAccounts_ShouldAgreeInNumber", SignInCardMarkup_WhenCountingLocalAccounts_ShouldAgreeInNumber),
            ("English_WhenMediumSeverityOrAverageCalc_ShouldNotShareTheTranslation", English_WhenMediumSeverityOrAverageCalc_ShouldNotShareTheTranslation),
            ("""Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours ("01:00", "every night at 01:00")""", () => Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours("01:00", "every night at 01:00")),
            ("""Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours ("sat 01:10", "on Saturday at 01:10")""", () => Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours("sat 01:10", "on Saturday at 01:10")),
            ("""Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours ("21:00", "every evening at 21:00")""", () => Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours("21:00", "every evening at 21:00")),
            ("""Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours ("*-*-1/2 02:00", "every 2 days at 02:00")""", () => Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours("*-*-1/2 02:00", "every 2 days at 02:00")),
            ("""Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours ("*-01-01 04:00", "on January 1 at 04:00")""", () => Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours("*-01-01 04:00", "on January 1 at 04:00")),
            ("""Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours ("*-*-01 03:00", "on day 1 of every month at 03:00")""", () => Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours("*-*-01 03:00", "on day 1 of every month at 03:00")),
            ("Schedule_WhenFrench_ShouldKeepTheFrenchHour", Schedule_WhenFrench_ShouldKeepTheFrenchHour));

        void MethodInLanguage_WhenReadInFrenchAndShownInEnglish_ShouldGiveTheMethodInEnglish()
        {
            string french;
            using (new CultureScope(Languages.FrenchCulture))
                french = Messages.Network_Firewall_Method_PfSense;
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.Multiple(() =>
            {
                Assert.That(NetworkReport.MethodInLanguage(french), Is.EqualTo("pfSense REST API"));
                Assert.That(NetworkReport.MethodInLanguage("autre méthode"), Is.EqualTo("autre méthode"));
                Assert.That(NetworkReport.MethodInLanguage(null), Is.Null);
            });
        }

        void SignInCardMarkup_WhenCountingLocalAccounts_ShouldAgreeInNumber()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Source("Wilco.Web", "Pages", "Settings", "SignInCard.razor"), Does.Contain("Words.N(_Methods.LocalAccountCount, T(\"compte\"), T(\"comptes\"))"));
                Assert.That(Text.English.ContainsKey("compte") && Text.English.ContainsKey("comptes"), Is.True);
                Assert.That(Words.N(1, "compte", "comptes"), Is.EqualTo("1 compte"));
            });
        }

        void English_WhenMediumSeverityOrAverageCalc_ShouldNotShareTheTranslation()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Text.English["moyenne"], Is.EqualTo("medium"));
                Assert.That(Text.English["moyenne@@calcul"], Is.EqualTo("average"));
                Assert.That(Source("Wilco.Web", "Pages", "Settings", "ReportMailPage.razor.cs"), Does.Contain("T(\"moyenne@@calcul\")"));
            });
        }

        void Schedule_WhenEnglish_ShouldWriteTheHourLikeTheOtherEnglishHours(string schedule, string expected)
        {
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.That(BackupJobRules.Schedule(schedule), Is.EqualTo(expected));
        }

        void Schedule_WhenFrench_ShouldKeepTheFrenchHour()
        {
            using var _ = new CultureScope(Languages.FrenchCulture);

            Assert.That(BackupJobRules.Schedule("sat 01:10"), Is.EqualTo("le samedi à 1 h 10"));
        }
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
