using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Service availability per day: one value per day, gaps left empty, percentage of the period, bar colors.</summary>
[TestFixture]
public sealed class ClientAvailabilityTests
{
    private static readonly DateOnly _Today = new(2026, 10, 7);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithMonths_WhenPurgedAndKeptDaysShareAMonth_ShouldAverageThemAndLeaveEarlierMonthsEmpty", WithMonths_WhenPurgedAndKeptDaysShareAMonth_ShouldAverageThemAndLeaveEarlierMonthsEmpty),
            ("Build_ShouldGiveOneValuePerDayFromTheOldest", Build_ShouldGiveOneValuePerDayFromTheOldest),
            ("Build_WhenNothingIsKnown_ShouldLeaveThePercentUnknown", Build_WhenNothingIsKnown_ShouldLeaveThePercentUnknown),
            ("Build_WhenTodayIsNotKeptYet_ShouldShowTheCurrentReadingAndAverage", Build_WhenTodayIsNotKeptYet_ShouldShowTheCurrentReadingAndAverage),
            ("Fold_WhenDaysArePurged_ShouldSumThemByServiceAndMonth", Fold_WhenDaysArePurged_ShouldSumThemByServiceAndMonth),
            ("WithMonths_WhenNothingIsKnown_ShouldLeaveEveryMonthEmpty", WithMonths_WhenNothingIsKnown_ShouldLeaveEveryMonthEmpty),
            ("Level_ShouldFollowTheThresholds (null, ClientCheckLevel.Unknown)", () => Level_ShouldFollowTheThresholds(null, ClientCheckLevel.Unknown)),
            ("Level_ShouldFollowTheThresholds (1.0, ClientCheckLevel.Ok)", () => Level_ShouldFollowTheThresholds(1.0, ClientCheckLevel.Ok)),
            ("Level_ShouldFollowTheThresholds (0.995, ClientCheckLevel.Ok)", () => Level_ShouldFollowTheThresholds(0.995, ClientCheckLevel.Ok)),
            ("Level_ShouldFollowTheThresholds (0.97, ClientCheckLevel.Warning)", () => Level_ShouldFollowTheThresholds(0.97, ClientCheckLevel.Warning)),
            ("Level_ShouldFollowTheThresholds (0.9, ClientCheckLevel.Critical)", () => Level_ShouldFollowTheThresholds(0.9, ClientCheckLevel.Critical)),
            ("Level_WhenOrangeIsAboveGreen_ShouldUseGreenForBoth", Level_WhenOrangeIsAboveGreen_ShouldUseGreenForBoth));

        void WithMonths_WhenPurgedAndKeptDaysShareAMonth_ShouldAverageThemAndLeaveEarlierMonthsEmpty()
        {
            var services = new[] { new ClientServiceAvailabilityDto { MonitorId = 1, Name = "Web" } };
            var months = new[] { new ClientUptimeMonth(1, new DateOnly(2026, 9, 1), 2.8, 3), new ClientUptimeMonth(1, new DateOnly(2026, 8, 1), 0.99, 1) };
            var kept = new[] { new ClientUptimeDay(1, new DateOnly(2026, 9, 30), 0.6), new ClientUptimeDay(1, _Today, 1) };

            var result = ClientAvailability.WithMonths(services, months, kept, _Today, 3).Single().Months;

            Assert.Multiple(() =>
            {
                Assert.That(result.Select(m => m.Month), Is.EqualTo(new[] { new DateOnly(2026, 8, 1), new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 1) }));
                Assert.That(result[0].Uptime, Is.EqualTo(0.99).Within(1e-9));
                Assert.That(result[1].Uptime, Is.EqualTo(0.85).Within(1e-9), "3 jours effacés et 1 gardé");
                Assert.That(result[2].Uptime, Is.EqualTo(1));
            });
        }

        void Build_ShouldGiveOneValuePerDayFromTheOldest()
        {
            var services = new[] { new ClientServiceDto { MonitorId = 1, Name = "acme · API", Family = "API", Uptime24h = 0.9, Uptime30d = 0.972 } };
            var days = new[] { new ClientUptimeDay(1, _Today.AddDays(-2), 1), new ClientUptimeDay(1, _Today, 0.5), new ClientUptimeDay(1, _Today.AddDays(-9), 0.1), new ClientUptimeDay(2, _Today, 0) };

            var result = ClientAvailability.Build(services, days, _Today, 3).Single();

            Assert.Multiple(() =>
            {
                Assert.That(result.Days, Is.EqualTo(new double?[] { 1, null, 0.5 }));
                Assert.That(result.Percent, Is.EqualTo(0.972), "badge d'Uptime Kuma sur 30 jours");
                Assert.That((result.Name, result.Family), Is.EqualTo(("acme · API", "API")));
            });
        }

        void Build_WhenNothingIsKnown_ShouldLeaveThePercentUnknown()
        {
            var result = ClientAvailability.Build([new ClientServiceDto { MonitorId = 1, Name = "Base" }], [], _Today, 30).Single();

            Assert.Multiple(() =>
            {
                Assert.That(result.Days, Has.Count.EqualTo(30));
                Assert.That(result.Days, Has.All.Null);
                Assert.That(result.Percent, Is.Null);
            });
        }

        void Build_WhenTodayIsNotKeptYet_ShouldShowTheCurrentReadingAndAverage()
        {
            var services = new[] { new ClientServiceDto { MonitorId = 1, Name = "Web", Uptime24h = 0.8 } };

            var result = ClientAvailability.Build(services, [new ClientUptimeDay(1, _Today.AddDays(-1), 1)], _Today, 2).Single();

            Assert.Multiple(() =>
            {
                Assert.That(result.Days, Is.EqualTo(new double?[] { 1, 0.8 }));
                Assert.That(result.Percent, Is.EqualTo(0.9).Within(1e-9));
            });
        }

        void Fold_WhenDaysArePurged_ShouldSumThemByServiceAndMonth()
        {
            var purged = new[] { new ClientUptimeDay(1, new DateOnly(2026, 8, 30), 1), new ClientUptimeDay(1, new DateOnly(2026, 8, 31), 0.5), new ClientUptimeDay(1, new DateOnly(2026, 9, 1), 0.9), new ClientUptimeDay(2, new DateOnly(2026, 8, 30), 2) };

            var result = ClientAvailability.Fold(purged).OrderBy(m => (m.MonitorId, m.Month)).ToList();

            Assert.That(result, Is.EqualTo(new[]
            {
                new ClientUptimeMonth(1, new DateOnly(2026, 8, 1), 1.5, 2), new ClientUptimeMonth(1, new DateOnly(2026, 9, 1), 0.9, 1),
                new ClientUptimeMonth(2, new DateOnly(2026, 8, 1), 1, 1)
            }));
        }

        void WithMonths_WhenNothingIsKnown_ShouldLeaveEveryMonthEmpty()
        {
            var services = new[] { new ClientServiceAvailabilityDto { MonitorId = 1, Name = "Web" } };

            var result = ClientAvailability.WithMonths(services, [], [], _Today, 12).Single().Months;

            Assert.That((result.Count, result.All(m => m.Uptime is null)), Is.EqualTo((12, true)));
        }

        void Level_ShouldFollowTheThresholds(double? uptime, ClientCheckLevel expected) =>
            Assert.That(ClientAvailability.Level(uptime, 99.5, 95), Is.EqualTo(expected));

        void Level_WhenOrangeIsAboveGreen_ShouldUseGreenForBoth() =>
            Assert.That(ClientAvailability.Level(0.97, 96, 99), Is.EqualTo(ClientCheckLevel.Ok));
    }
}
