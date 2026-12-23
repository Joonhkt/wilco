using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Raw capacity thresholds of Ceph shared by Health and the Ceph page (public settings sante.seuils.ceph-*).</summary>
[TestFixture]
public sealed class CephCapacityThresholdsTests
{
    private static readonly string _Warning = HealthSettings.CephCapacityWarningPercent.Key;
    private static readonly string _Critical = HealthSettings.CephCapacityCriticalPercent.Key;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Default_ShouldWarnFrom75AndBeCriticalFrom85Percent", Default_ShouldWarnFrom75AndBeCriticalFrom85Percent),
            ("Marker_ShouldBe80PercentByDefaultAndFollowItsSetting", Marker_ShouldBe80PercentByDefaultAndFollowItsSetting),
            ("From_WhenPublicSettingsGiveOtherValues_ShouldUseThem", From_WhenPublicSettingsGiveOtherValues_ShouldUseThem),
            ("From_WhenCriticalIsBelowWarning_ShouldRaiseCriticalToTheWarning", From_WhenCriticalIsBelowWarning_ShouldRaiseCriticalToTheWarning),
            ("From_WhenValuesAreMissingOrUnreadable_ShouldFallBackToTheDefaults", From_WhenValuesAreMissingOrUnreadable_ShouldFallBackToTheDefaults),
            ("""UsageLevel_ShouldColorWithTheThresholdsNotTheGenericGauge (0.70, "usage-ok")""", () => UsageLevel_ShouldColorWithTheThresholdsNotTheGenericGauge(0.70, "usage-ok")),
            ("""UsageLevel_ShouldColorWithTheThresholdsNotTheGenericGauge (0.75, "usage-warning")""", () => UsageLevel_ShouldColorWithTheThresholdsNotTheGenericGauge(0.75, "usage-warning")),
            ("""UsageLevel_ShouldColorWithTheThresholdsNotTheGenericGauge (0.85, "usage-critical")""", () => UsageLevel_ShouldColorWithTheThresholdsNotTheGenericGauge(0.85, "usage-critical")));

        void Default_ShouldWarnFrom75AndBeCriticalFrom85Percent()
        {
            var thresholds = CephCapacityThresholds.Default;

            Assert.Multiple(() =>
            {
                Assert.That((thresholds.Warning, thresholds.Critical), Is.EqualTo((0.75, 0.85)));
                Assert.That(thresholds.Severity(0.749), Is.Null);
                Assert.That(thresholds.Severity(0.75), Is.EqualTo(HealthSeverity.Warning));
                Assert.That(thresholds.Severity(0.85), Is.EqualTo(HealthSeverity.Critical));
            });
        }

        void Marker_ShouldBe80PercentByDefaultAndFollowItsSetting()
        {
            var custom = CephCapacityThresholds.From(new Dictionary<string, string> { [InterfaceSettings.CephMarkerPercent.Key] = "70" });

            Assert.Multiple(() =>
            {
                Assert.That(CephCapacityThresholds.Default.Marker, Is.EqualTo(0.80));
                Assert.That(custom.Marker, Is.EqualTo(0.70));
                Assert.That((custom.Warning, custom.Critical), Is.EqualTo((0.75, 0.85)), "les seuils gardent leur défaut");
            });
        }

        void From_WhenPublicSettingsGiveOtherValues_ShouldUseThem()
        {
            var thresholds = CephCapacityThresholds.From(new Dictionary<string, string> { [_Warning] = "60", [_Critical] = "70" });

            Assert.Multiple(() =>
            {
                Assert.That((thresholds.Warning, thresholds.Critical), Is.EqualTo((0.60, 0.70)));
                Assert.That(thresholds.Severity(0.65), Is.EqualTo(HealthSeverity.Warning));
                Assert.That(thresholds.Severity(0.70), Is.EqualTo(HealthSeverity.Critical));
            });
        }

        void From_WhenCriticalIsBelowWarning_ShouldRaiseCriticalToTheWarning()
        {
            var thresholds = CephCapacityThresholds.From(new Dictionary<string, string> { [_Warning] = "80", [_Critical] = "70" });

            Assert.Multiple(() =>
            {
                Assert.That((thresholds.Warning, thresholds.Critical), Is.EqualTo((0.80, 0.80)));
                Assert.That(thresholds.Severity(0.75), Is.Null);
                Assert.That(thresholds.Severity(0.80), Is.EqualTo(HealthSeverity.Critical));
            });
        }

        void From_WhenValuesAreMissingOrUnreadable_ShouldFallBackToTheDefaults()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephCapacityThresholds.From((IReadOnlyDictionary<string, string>?)null), Is.EqualTo(CephCapacityThresholds.Default), "API injoignable");
                Assert.That(CephCapacityThresholds.From(new Dictionary<string, string> { [_Warning] = "beaucoup" }), Is.EqualTo(CephCapacityThresholds.Default));
            });
        }

        void UsageLevel_ShouldColorWithTheThresholdsNotTheGenericGauge(double used, string expected) =>
            Assert.That(CephCapacityThresholds.Default.UsageLevel(used), Is.EqualTo(expected), "jauge générique : orange à 70 %, rouge à 90 %");
    }
}
