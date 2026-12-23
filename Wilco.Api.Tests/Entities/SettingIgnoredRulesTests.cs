using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ignored value of the Settings page: the closest bound to propose, and the "Ignored" filter.</summary>
[TestFixture]
public sealed class SettingIgnoredRulesTests
{
    private static SettingDto Setting(string? ignored, SettingType type = SettingType.Integer) => new()
    {
        Key = "pbs.age.alerte", Group = "g", Label = "Alerte", Default = "72", Value = "72", Type = type, Min = 1, Max = 720, IgnoredValue = ignored
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound ("800", "720")""", () => NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound("800", "720")),
            ("""NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound ("0", "1")""", () => NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound("0", "1")),
            ("""NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound ("abc", null)""", () => NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound("abc", null)),
            ("NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound (null, null)", () => NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound(null, null)),
            ("NearestAccepted_WhenNotANumber_ShouldProposeNothing", NearestAccepted_WhenNotANumber_ShouldProposeNothing),
            ("Ignored_WhenFiltering_ShouldKeepOnlyTheRefusedValues", Ignored_WhenFiltering_ShouldKeepOnlyTheRefusedValues));

        void NearestAccepted_WhenTheSavedValueIsRefused_ShouldProposeTheClosestBound(string? saved, string? expected) =>
            Assert.That(SettingRules.NearestAccepted(Setting(saved)), Is.EqualTo(expected));

        void NearestAccepted_WhenNotANumber_ShouldProposeNothing() =>
            Assert.That(SettingRules.NearestAccepted(Setting("x", SettingType.Text)), Is.Null);

        void Ignored_WhenFiltering_ShouldKeepOnlyTheRefusedValues() =>
            Assert.That(SettingRules.Ignored([Setting("800"), Setting(null)]), Has.Count.EqualTo(1));
    }
}
