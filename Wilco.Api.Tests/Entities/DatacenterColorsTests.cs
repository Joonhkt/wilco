using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Color of a datacenter: the chosen one if it belongs to the palette, otherwise that of its number.</summary>
[TestFixture]
public sealed class DatacenterColorsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenChosenOrNot_ShouldPickAPaletteColor (1, null)", () => Assert.That(Of_WhenChosenOrNot_ShouldPickAPaletteColor(1, null), Is.EqualTo("#7C5CFA"))),
            ("""Of_WhenChosenOrNot_ShouldPickAPaletteColor (2, "")""", () => Assert.That(Of_WhenChosenOrNot_ShouldPickAPaletteColor(2, ""), Is.EqualTo("#0EA5A4"))),
            ("Of_WhenChosenOrNot_ShouldPickAPaletteColor (9, null)", () => Assert.That(Of_WhenChosenOrNot_ShouldPickAPaletteColor(9, null), Is.EqualTo("#7C5CFA"))),
            ("""Of_WhenChosenOrNot_ShouldPickAPaletteColor (1, "#ec4899")""", () => Assert.That(Of_WhenChosenOrNot_ShouldPickAPaletteColor(1, "#ec4899"), Is.EqualTo("#EC4899"))),
            ("""Of_WhenChosenOrNot_ShouldPickAPaletteColor (1, "#123456")""", () => Assert.That(Of_WhenChosenOrNot_ShouldPickAPaletteColor(1, "#123456"), Is.EqualTo("#7C5CFA"))),
            ("""IsValid_ShouldOnlyAcceptThePalette (" #4f46e5 ")""", () => Assert.That(IsValid_ShouldOnlyAcceptThePalette(" #4f46e5 "), Is.EqualTo(true))),
            ("""IsValid_ShouldOnlyAcceptThePalette ("red")""", () => Assert.That(IsValid_ShouldOnlyAcceptThePalette("red"), Is.EqualTo(false))),
            ("""IsValid_ShouldOnlyAcceptThePalette ("#7C5CFA;background:url(x)")""", () => Assert.That(IsValid_ShouldOnlyAcceptThePalette("#7C5CFA;background:url(x)"), Is.EqualTo(false))));

        string Of_WhenChosenOrNot_ShouldPickAPaletteColor(int number, string? chosen) => DatacenterColors.Of(number, chosen);

        bool IsValid_ShouldOnlyAcceptThePalette(string color) => DatacenterColors.IsValid(color);
    }
}
