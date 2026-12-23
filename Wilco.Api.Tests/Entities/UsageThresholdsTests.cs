using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>A single set of gauge thresholds, the 70 / 90 setting everywhere.</summary>
[TestFixture]
public sealed class UsageThresholdsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("From_ShouldReadThePublicSettingsAndKeepTheCriticalAboveTheWarning", From_ShouldReadThePublicSettingsAndKeepTheCriticalAboveTheWarning),
            ("Default_ShouldBeTheSettingDefaults", Default_ShouldBeTheSettingDefaults),
            ("""Level_WithTheDefaults_ShouldMatchEveryGauge (0.69, "usage-ok")""", () => Level_WithTheDefaults_ShouldMatchEveryGauge(0.69, "usage-ok")),
            ("""Level_WithTheDefaults_ShouldMatchEveryGauge (0.75, "usage-warning")""", () => Level_WithTheDefaults_ShouldMatchEveryGauge(0.75, "usage-warning")),
            ("""Level_WithTheDefaults_ShouldMatchEveryGauge (0.9, "usage-critical")""", () => Level_WithTheDefaults_ShouldMatchEveryGauge(0.9, "usage-critical")));

        void From_ShouldReadThePublicSettingsAndKeepTheCriticalAboveTheWarning()
        {
            var read = UsageThresholds.From(new Dictionary<string, string>
            {
                [FicheVmSettings.UsageWarningPercent.Key] = "60", [FicheVmSettings.UsageCriticalPercent.Key] = "80"
            });
            var crossed = UsageThresholds.From(new Dictionary<string, string>
            {
                [FicheVmSettings.UsageWarningPercent.Key] = "85", [FicheVmSettings.UsageCriticalPercent.Key] = "75"
            });

            Assert.Multiple(() =>
            {
                Assert.That(read.Level(0.65), Is.EqualTo("usage-warning"), "orange à 60 %");
                Assert.That(read.Level(0.8), Is.EqualTo("usage-critical"), "rouge à 80 %");
                Assert.That(crossed.Critical, Is.EqualTo(0.85), "le rouge jamais sous l'orange");
                Assert.That(UsageThresholds.From(null), Is.EqualTo(UsageThresholds.Default), "paramètres illisibles : les défauts");
                Assert.That(UsageThresholds.From(new Dictionary<string, string> { [FicheVmSettings.UsageWarningPercent.Key] = "abc" }), Is.EqualTo(UsageThresholds.Default));
            });
        }

        void Default_ShouldBeTheSettingDefaults() =>
            Assert.That((UsageThresholds.Default.Warning, UsageThresholds.Default.Critical), Is.EqualTo((0.7, 0.9)));

        void Level_WithTheDefaults_ShouldMatchEveryGauge(double fraction, string expected) =>
            Assert.That(UsageThresholds.Default.Level(fraction), Is.EqualTo(expected));
    }
}
