using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class SummaryGaugesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    private static NodeRrdPointDto Point(int minutesAgo, double? cpu, long? used = null, long? total = null) =>
        new() { Time = _Now.AddMinutes(-minutesAgo), Cpu = cpu, MemUsed = used, MemTotal = total };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MostLoaded_ShouldPickTheHighestFractionAndTheFirstOnATie", MostLoaded_ShouldPickTheHighestFractionAndTheFirstOnATie),
            ("MostLoaded_WhenNothingIsRead_ShouldBeNull", MostLoaded_WhenNothingIsRead_ShouldBeNull),
            ("Series_ShouldWeighTheCpuByCoresAndSumTheRam", Series_ShouldWeighTheCpuByCoresAndSumTheRam),
            ("Series_ShouldAverageByQuarterHourAndIgnorePointsOutsideTheWindow", Series_ShouldAverageByQuarterHourAndIgnorePointsOutsideTheWindow),
            ("Series_WhenAPointHasNoValue_ShouldSkipItAndWhenNoPointShouldBeEmpty", Series_WhenAPointHasNoValue_ShouldSkipItAndWhenNoPointShouldBeEmpty),
            ("SpreadLabels_ShouldKeepTheNamesApartInTheirOriginalOrder", SpreadLabels_ShouldKeepTheNamesApartInTheirOriginalOrder),
            ("Gauges_ShouldKeepTheRingsByDefaultAndAcceptOnlyTheTwoForms", Gauges_ShouldKeepTheRingsByDefaultAndAcceptOnlyTheTwoForms));

        void Gauges_ShouldKeepTheRingsByDefaultAndAcceptOnlyTheTwoForms()
        {
            var type = DashboardCatalog.Find(DashboardCatalog.Gauges)!;
            WidgetPlacement With(string? form) => new()
            {
                Id = "g", Type = DashboardCatalog.Gauges, Size = WidgetSize.Full,
                Settings = form is null ? [] : new Dictionary<string, string> { [DashboardCatalog.FormKey] = form }
            };

            Assert.Multiple(() =>
            {
                Assert.That(type.Value(With(null), DashboardCatalog.FormKey), Is.EqualTo(DashboardCatalog.FormRings), "l'actuel par défaut");
                Assert.That(type.Value(With(DashboardCatalog.FormSummary), DashboardCatalog.FormKey), Is.EqualTo(DashboardCatalog.FormSummary));
                Assert.That(type.Setting(DashboardCatalog.FormKey)!.Choices!.Select(c => c.Value),
                    Is.EqualTo(new[] { DashboardCatalog.FormRings, DashboardCatalog.FormSummary }));
                Assert.That(DashboardLayouts.Validate([With(DashboardCatalog.FormSummary)], 30), Is.Null);
                Assert.That(DashboardLayouts.Validate([With("inconnue")], 30), Is.Not.Null, "une forme inconnue est refusée");
            });
        }

        void MostLoaded_ShouldPickTheHighestFractionAndTheFirstOnATie()
        {
            var picked = SummaryGauges.MostLoaded([
                new(SummaryResource.Cpu, 0.19, 0.34), new(SummaryResource.Ram, 0.803, 0.83), new(SummaryResource.Storage, 0.529, null)]);
            var tie = SummaryGauges.MostLoaded([new(SummaryResource.Cpu, 0.5, null), new(SummaryResource.Ram, 0.5, null)]);
            var critical = SummaryGauges.MostLoaded([new(SummaryResource.Ram, 0.8, null), new(SummaryResource.Storage, 0.914, 0.914)]);

            Assert.Multiple(() =>
            {
                Assert.That(picked!.Resource, Is.EqualTo(SummaryResource.Ram), "la RAM passe devant");
                Assert.That(picked.Peak, Is.EqualTo(0.83));
                Assert.That(tie!.Resource, Is.EqualTo(SummaryResource.Cpu), "à égalité, la première");
                Assert.That(critical!.Resource, Is.EqualTo(SummaryResource.Storage), "le chiffre change tout seul quand une autre ressource passe devant");
            });
        }

        void MostLoaded_WhenNothingIsRead_ShouldBeNull() =>
            Assert.That(SummaryGauges.MostLoaded([]), Is.Null);

        void Series_ShouldWeighTheCpuByCoresAndSumTheRam()
        {
            // Node A: 8 cores at 50%, 10 GB out of 20; node B: 2 cores at 100%, 10 GB out of 30.
            var series = SummaryGauges.Series([
                new SummaryNodeHistory(8, [Point(10, 0.5, 10, 20)]),
                new SummaryNodeHistory(2, [Point(10, 1.0, 10, 30)])], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(series.Cpu, Has.Count.EqualTo(1));
                Assert.That(series.Cpu[0].Value, Is.EqualTo(0.6).Within(1e-9), "(8 x 0,5 + 2 x 1) / 10");
                Assert.That(series.Ram[0].Value, Is.EqualTo(0.4).Within(1e-9), "20 sur 50");
                Assert.That(series.IsEmpty, Is.False);
            });
        }

        void Series_ShouldAverageByQuarterHourAndIgnorePointsOutsideTheWindow()
        {
            var series = SummaryGauges.Series([new SummaryNodeHistory(4, [
                Point(30, 0.2), Point(29, 0.4),   // same quarter hour: 0.3
                Point(10, 0.8),
                Point(25 * 60, 1.0),              // outside the 24 h
                Point(-5, 1.0)])], _Now);         // in the future

            Assert.Multiple(() =>
            {
                Assert.That(series.Cpu.Select(p => p.Value), Is.EqualTo(new[] { 0.3, 0.8 }).Within(1e-9));
                Assert.That(series.Cpu[0].Time, Is.LessThan(series.Cpu[1].Time), "de la plus ancienne à la plus récente");
            });
        }

        void Series_WhenAPointHasNoValue_ShouldSkipItAndWhenNoPointShouldBeEmpty()
        {
            var partial = SummaryGauges.Series([new SummaryNodeHistory(0, [Point(10, null, 5, 10)])], _Now);
            var none = SummaryGauges.Series([], _Now);
            var noRam = SummaryGauges.Series([new SummaryNodeHistory(4, [Point(10, 0.5, 5, 0)])], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(partial.Cpu, Is.Empty, "pas de CPU lu : pas de point");
                Assert.That(partial.Ram[0].Value, Is.EqualTo(0.5));
                Assert.That(none.IsEmpty, Is.True);
                Assert.That(noRam.Ram, Is.Empty, "RAM totale nulle : ignorée");
            });
        }

        void SpreadLabels_ShouldKeepTheNamesApartInTheirOriginalOrder()
        {
            var close = SummaryGauges.SpreadLabels([100, 98], 12);
            var far = SummaryGauges.SpreadLabels([20, 100], 12);

            Assert.Multiple(() =>
            {
                Assert.That(close[1], Is.EqualTo(98), "le plus haut garde sa place");
                Assert.That(close[0], Is.EqualTo(110), "le plus bas descend");
                Assert.That(far, Is.EqualTo(new[] { 20.0, 100.0 }), "assez écartés : inchangés");
            });
        }
    }
}
