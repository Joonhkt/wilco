using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboLifelineTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compute_WhenDefaultSettings_ShouldDrawTwoTilesAfterTheLifetime", Compute_WhenDefaultSettings_ShouldDrawTwoTilesAfterTheLifetime),
            ("Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine (1, 0, 0, 1, 0)", () => Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine(1, 0, 0, 1, 0)),
            ("Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine (365, 90, 30, 1, 12)", () => Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine(365, 90, 30, 1, 12)),
            ("Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine (1, 90, 30, 365, 3)", () => Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine(1, 90, 30, 365, 3)),
            ("Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine (30, 0, 0, 30, 3)", () => Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine(30, 0, 0, 30, 3)),
            ("Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine (365, 0, 30, 365, 2)", () => Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine(365, 0, 30, 365, 2)),
            ("Compute_WhenNoSelfServiceExtension_ShouldLeaveOnlyTheRequest", Compute_WhenNoSelfServiceExtension_ShouldLeaveOnlyTheRequest),
            ("Compute_WhenMoreExtensionsThanTiles_ShouldGroupThemInOneTile", Compute_WhenMoreExtensionsThanTiles_ShouldGroupThemInOneTile),
            ("Compute_WhenReminderIsZero_ShouldSitAtTheExpiry", Compute_WhenReminderIsZero_ShouldSitAtTheExpiry),
            ("Compute_WhenReminderCoversTheLifetime_ShouldSitAtTheCreation", Compute_WhenReminderCoversTheLifetime_ShouldSitAtTheCreation));

        void Compute_WhenDefaultSettings_ShouldDrawTwoTilesAfterTheLifetime()
        {
            var layout = LaboLifeline.Compute(30, 7, 3, 30, 2);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Tiles, Is.EqualTo(2));
                Assert.That(layout.Grouped, Is.False);
                Assert.That(layout.Lifetime, Is.EqualTo(25));
                Assert.That(layout.Tile, Is.EqualTo(25));
                Assert.That(layout.Grace, Is.EqualTo(12), "délai court : largeur minimale");
                Assert.That(layout.Reminder, Is.EqualTo(90), "J-3 sur 30 jours : aux 9 dixièmes de la durée de vie");
                Assert.That(layout.Request, Is.EqualTo(25));
            });
        }

        void Compute_WhenExtremeSettings_ShouldKeepEveryPartInsideTheLine(int lifetime, int grace, int reminder, int extension, int extensions)
        {
            var layout = LaboLifeline.Compute(lifetime, grace, reminder, extension, extensions);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Lifetime, Is.InRange(24, 60));
                Assert.That(layout.Lifetime + layout.Grace, Is.LessThanOrEqualTo(100));
                Assert.That(layout.Request, Is.GreaterThanOrEqualTo(16), "la demande aux administrateurs garde sa place");
                Assert.That(layout.Reminder, Is.InRange(0, 100));
            });
        }

        void Compute_WhenNoSelfServiceExtension_ShouldLeaveOnlyTheRequest()
        {
            var layout = LaboLifeline.Compute(30, 7, 3, 30, 0);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Tiles, Is.Zero);
                Assert.That(layout.Tile, Is.Zero);
                Assert.That(layout.Request, Is.EqualTo(100 - layout.Lifetime));
            });
        }

        void Compute_WhenMoreExtensionsThanTiles_ShouldGroupThemInOneTile()
        {
            var layout = LaboLifeline.Compute(30, 7, 3, 30, 6);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Tiles, Is.EqualTo(1));
                Assert.That(layout.Grouped, Is.True);
            });
        }

        void Compute_WhenReminderIsZero_ShouldSitAtTheExpiry() =>
            Assert.That(LaboLifeline.Compute(30, 7, 0, 30, 2).Reminder, Is.EqualTo(100));

        void Compute_WhenReminderCoversTheLifetime_ShouldSitAtTheCreation() =>
            Assert.That(LaboLifeline.Compute(10, 7, 30, 30, 2).Reminder, Is.Zero);
    }
}

[TestFixture]
public sealed class LaboDayTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Stops_ShouldGoFromZeroToHundredInOrder", Stops_ShouldGoFromZeroToHundredInOrder),
            ("Stops_WhenResetBeforeMidnight_ShouldFadeAcrossMidnight", Stops_WhenResetBeforeMidnight_ShouldFadeAcrossMidnight),
            ("Stops_WhenDefaultHours_ShouldBeNightFromTheEveningToTheReset", Stops_WhenDefaultHours_ShouldBeNightFromTheEveningToTheReset),
            ("Percent_ShouldPlaceTheHourOnTheDay (0, 0)", () => Percent_ShouldPlaceTheHourOnTheDay(0, 0)),
            ("Percent_ShouldPlaceTheHourOnTheDay (2, 8.33)", () => Percent_ShouldPlaceTheHourOnTheDay(2, 8.33)),
            ("Percent_ShouldPlaceTheHourOnTheDay (20, 83.33)", () => Percent_ShouldPlaceTheHourOnTheDay(20, 83.33)),
            ("Percent_ShouldPlaceTheHourOnTheDay (24, 100)", () => Percent_ShouldPlaceTheHourOnTheDay(24, 100)));

        void Stops_ShouldGoFromZeroToHundredInOrder()
        {
            foreach (var (shutdown, reset) in new[] { (0, 0), (23, 0), (6, 5), (12, 12), (20, 2) })
            {
                var stops = LaboDay.Stops(shutdown, reset);
                Assert.Multiple(() =>
                {
                    Assert.That(stops[0].Percent, Is.Zero);
                    Assert.That(stops[^1].Percent, Is.EqualTo(100));
                    Assert.That(stops.Select(s => s.Percent), Is.Ordered);
                    Assert.That(stops.Select(s => s.Day), Is.All.InRange(0, 1));
                });
            }
        }

        void Stops_WhenResetBeforeMidnight_ShouldFadeAcrossMidnight()
        {
            var stops = LaboDay.Stops(20, 22);

            Assert.Multiple(() =>
            {
                Assert.That(stops[0], Is.EqualTo(new LaboDayStop(0, 0.4)), "minuit : 2 h de fondu sur 5");
                Assert.That(stops, Does.Contain(new LaboDayStop(12.5, 1)), "jour à 3 h");
                Assert.That(stops, Does.Contain(new LaboDayStop(91.67, 0)), "nuit jusqu'à 22 h");
                Assert.That(stops[^1], Is.EqualTo(new LaboDayStop(100, 0.4)));
            });
        }

        void Stops_WhenDefaultHours_ShouldBeNightFromTheEveningToTheReset()
        {
            var stops = LaboDay.Stops(20, 2);

            Assert.That(stops, Is.EqualTo(new[]
            {
                new LaboDayStop(0, 0), new LaboDayStop(8.33, 0), new LaboDayStop(29.17, 1), new LaboDayStop(83.33, 1), new LaboDayStop(83.33, 0),
                new LaboDayStop(100, 0)
            }));
        }

        void Percent_ShouldPlaceTheHourOnTheDay(int hour, double percent) => Assert.That(LaboDay.Percent(hour), Is.EqualTo(percent));
    }
}
