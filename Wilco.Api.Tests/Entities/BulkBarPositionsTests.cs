using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Position of the bulk actions bar: the person's choice, otherwise that of Settings, otherwise at the bottom.</summary>
[TestFixture]
public sealed class BulkBarPositionsTests
{
    private static readonly (string? chosen, string? fallback, string expected)[] Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenBottomCases =
    [
        ("top", "bottom", "top"),
        (" TOP ", null, "top"),
        (null, "top", "top"),
        ("gauche", "top", "top"),
        (null, null, "bottom"),
        (null, "xx", "bottom"),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenBottom", Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenBottom),
            ("Setting_ShouldDefaultToTheBottomWithBothChoices", Setting_ShouldDefaultToTheBottomWithBothChoices));

        void Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenBottom()
        {
            var fautes = new List<string>();
            foreach (var (chosen, fallback, expected) in Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenBottomCases)
            {
                try { Check(chosen, fallback, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({chosen}, {fallback}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? chosen, string? fallback, string expected)
            {
                Assert.That(BulkBarPositions.Effective(chosen, fallback), Is.EqualTo(expected));
            }
        }

        void Setting_ShouldDefaultToTheBottomWithBothChoices()
        {
            var setting = InterfaceSettings.BulkBarPosition;

            Assert.Multiple(() =>
            {
                Assert.That(setting.Group, Is.EqualTo(SettingGroups.Interface));
                Assert.That(setting.Default, Is.EqualTo(BulkBarPositions.Bottom), "en bas, quel que soit le thème");
                Assert.That(setting.Choices!.Select(c => c.Value), Is.EqualTo(new[] { BulkBarPositions.Bottom, BulkBarPositions.Top }));
            });
        }
    }
}
