using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Expected duration of the Load report: median of the last 5 reads, curve of the bar.</summary>
[TestFixture]
public sealed class LoadReportEtaRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Add_WhenMoreThanFive_ShouldKeepLastFive", Add_WhenMoreThanFive_ShouldKeepLastFive),
            ("Fraction_WhenTimeGrows_ShouldGrow", Fraction_WhenTimeGrows_ShouldGrow),
            ("Seconds_WhenNoHistory_ShouldUseDefault", Seconds_WhenNoHistory_ShouldUseDefault),
            ("Seconds_WhenSeveralReads_ShouldBeMedian", Seconds_WhenSeveralReads_ShouldBeMedian),
            ("Seconds_WhenEvenCount_ShouldAverageMiddle", Seconds_WhenEvenCount_ShouldAverageMiddle),
            ("Key_WhenNoDatacenter_ShouldUseAll", Key_WhenNoDatacenter_ShouldUseAll),
            ("Fraction_WhenLongPast_ShouldStayBelowFull", Fraction_WhenLongPast_ShouldStayBelowFull),
            ("RemainingSeconds_WhenPastExpected_ShouldBeNull", RemainingSeconds_WhenPastExpected_ShouldBeNull),
            ("RemainingSeconds_WhenBefore_ShouldRoundUp", RemainingSeconds_WhenBefore_ShouldRoundUp));

        void Add_WhenMoreThanFive_ShouldKeepLastFive() =>
            Assert.That(LoadReportEtaRules.Add([1, 2, 3, 4, 5], 6), Is.EqualTo(new[] { 2d, 3, 4, 5, 6 }));

        void Fraction_WhenTimeGrows_ShouldGrow() =>
            Assert.That(LoadReportEtaRules.Fraction(8, 10), Is.GreaterThan(LoadReportEtaRules.Fraction(2, 10)));

        void Seconds_WhenNoHistory_ShouldUseDefault() => Assert.That(LoadReportEtaRules.Seconds([], 15), Is.EqualTo(15));

        void Seconds_WhenSeveralReads_ShouldBeMedian() => Assert.That(LoadReportEtaRules.Seconds([30, 10, 12], 15), Is.EqualTo(12));

        void Seconds_WhenEvenCount_ShouldAverageMiddle() => Assert.That(LoadReportEtaRules.Seconds([10, 20, 12, 14], 15), Is.EqualTo(13));

        void Key_WhenNoDatacenter_ShouldUseAll() => Assert.That(LoadReportEtaRules.Key(null, "month", true), Is.EqualTo("*|month|refresh"));

        void Fraction_WhenLongPast_ShouldStayBelowFull() => Assert.That(LoadReportEtaRules.Fraction(10000, 10), Is.LessThanOrEqualTo(0.95));

        void RemainingSeconds_WhenPastExpected_ShouldBeNull() => Assert.That(LoadReportEtaRules.RemainingSeconds(11, 10), Is.Null);

        void RemainingSeconds_WhenBefore_ShouldRoundUp() => Assert.That(LoadReportEtaRules.RemainingSeconds(4.2, 10), Is.EqualTo(6));
    }
}
