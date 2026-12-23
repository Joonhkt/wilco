using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Period of new and gone services of Reports › Services: kept value, bounds, rule shared by the interface and the API.</summary>
[TestFixture]
public sealed class ServicePeriodsTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenValueGiven_ShouldFallBackTo24Hours", Parse_WhenValueGiven_ShouldFallBackTo24Hours),
            ("Bounds_WhenPresetOrCustom_ShouldEndNowOrAfterTheLastDay", Bounds_WhenPresetOrCustom_ShouldEndNowOrAfterTheLastDay),
            ("Validate_WhenPeriodIsReversedOrEndsInTheFuture_ShouldRefuseIt", Validate_WhenPeriodIsReversedOrEndsInTheFuture_ShouldRefuseIt),
            ("Format_WhenParsedBack_ShouldGiveTheSamePeriod", Format_WhenParsedBack_ShouldGiveTheSamePeriod),
            ("Bounds_WhenAllHistoryIsChosen_ShouldBeAcceptedByTheValidationEvenAfterAMinute", Bounds_WhenAllHistoryIsChosen_ShouldBeAcceptedByTheValidationEvenAfterAMinute));

        void Parse_WhenValueGiven_ShouldFallBackTo24Hours()
        {
            (string? value, ServicePeriodKind expected)[] table =
            [
                (null, ServicePeriodKind.Day),
                ("", ServicePeriodKind.Day),
                ("24h", ServicePeriodKind.Day),
                ("7j", ServicePeriodKind.Week),
                ("30j", ServicePeriodKind.Month),
                ("tous", ServicePeriodKind.All),
                ("2026-10-01..2026-10-15", ServicePeriodKind.Custom),
                ("2026-13-01..2026-10-15", ServicePeriodKind.Day),
                ("n'importe quoi", ServicePeriodKind.Day),
            ];
            var fautes = new List<string>();
            foreach (var (value, expected) in table)
                try { Parse_WhenValueGiven_ShouldFallBackTo24HoursCas(value, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({value}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Bounds_WhenPresetOrCustom_ShouldEndNowOrAfterTheLastDay()
        {
            var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");

            Assert.Multiple(() =>
            {
                Assert.That(ServicePeriods.Bounds(ServicePeriod.Default, Now, zone), Is.EqualTo((Now.AddHours(-24), Now)));
                Assert.That(ServicePeriods.Bounds(new ServicePeriod(ServicePeriodKind.Week), Now, zone), Is.EqualTo((Now.AddDays(-7), Now)));
                Assert.That(ServicePeriods.Bounds(new ServicePeriod(ServicePeriodKind.Month), Now, zone), Is.EqualTo((Now.AddDays(-30), Now)));
                Assert.That(ServicePeriods.Bounds(new ServicePeriod(ServicePeriodKind.All), Now, zone), Is.EqualTo((DateTimeOffset.UnixEpoch, Now)),
                    "Tous : jusqu'à la première lecture possible, aucune borne de garde");
                Assert.That(ServicePeriods.Bounds(new ServicePeriod(ServicePeriodKind.Custom, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1)), Now, zone),
                    Is.EqualTo((new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.FromHours(2)), new DateTimeOffset(2026, 10, 2, 0, 0, 0, TimeSpan.FromHours(2)))),
                    "un seul jour : de minuit à minuit, heure locale");
                Assert.That(ServicePeriods.Bounds(new ServicePeriod(ServicePeriodKind.Custom, new DateOnly(2026, 10, 1)), Now, zone), Is.Null);
            });
        }

        void Validate_WhenPeriodIsReversedOrEndsInTheFuture_ShouldRefuseIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ServicePeriods.Validate(Now.AddDays(-30), Now, Now), Is.Null);
                Assert.That(ServicePeriods.Validate(Now.AddDays(-1), Now.AddHours(36), Now), Is.Null, "dernier jour : aujourd'hui, jusqu'à minuit");
                Assert.That(ServicePeriods.Validate(Now, Now.AddDays(-1), Now), Is.EqualTo(Messages.Jobs_Validation_Period));
                Assert.That(ServicePeriods.Validate(Now, Now, Now), Is.EqualTo(Messages.Jobs_Validation_Period));
                Assert.That(ServicePeriods.Validate(Now.AddDays(-4000), Now, Now), Is.Null, "aucune borne en arrière : l'historique n'est jamais purgé");
                Assert.That(ServicePeriods.Validate(Now.AddDays(3), Now.AddDays(4), Now), Is.Not.Null);
            });
        }

        void Format_WhenParsedBack_ShouldGiveTheSamePeriod()
        {
            var custom = new ServicePeriod(ServicePeriodKind.Custom, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 15));

            Assert.Multiple(() =>
            {
                Assert.That(ServicePeriods.Format(custom), Is.EqualTo("2026-10-01..2026-10-15"));
                Assert.That(ServicePeriods.Parse(ServicePeriods.Format(custom)), Is.EqualTo(custom));
                Assert.That(ServicePeriods.Format(new ServicePeriod(ServicePeriodKind.Custom)), Is.EqualTo("24h"), "jours manquants : rien de gardé");
            });
        }

        void Bounds_WhenAllHistoryIsChosen_ShouldBeAcceptedByTheValidationEvenAfterAMinute()
        {
            var (from, to) = ServicePeriods.Bounds(new ServicePeriod(ServicePeriodKind.All), Now, TimeZoneInfo.Utc)!.Value;

            Assert.Multiple(() =>
            {
                Assert.That(ServicePeriods.Validate(from, to, Now.AddMinutes(1)), Is.Null);
                Assert.That(ServicePeriods.Format(new ServicePeriod(ServicePeriodKind.All)), Is.EqualTo("tous"));
                Assert.That(ServicePeriods.Parse("tous"), Is.EqualTo(new ServicePeriod(ServicePeriodKind.All)));
            });
        }
    }

    private static void Parse_WhenValueGiven_ShouldFallBackTo24HoursCas(string? value, ServicePeriodKind expected) =>
        Assert.That(ServicePeriods.Parse(value).Kind, Is.EqualTo(expected));
}
