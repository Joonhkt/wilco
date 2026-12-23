using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DisplayScalesTests
{
    private static readonly (string? code, string expected)[] Css_WhenCodeGiven_ShouldReturnInvariantFactorCases =
    [
        ("small", "0.9"),
        ("medium", "1.0"),
        ("large", "1.1"),
        ("xlarge", "1.2"),
        (" XLarge ", "1.2"),
        (null, "1.0"),
        ("", "1.0"),
        ("enorme", "1.0"),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Css_WhenCodeGiven_ShouldReturnInvariantFactor", Css_WhenCodeGiven_ShouldReturnInvariantFactor),
            ("All_ShouldListFourSizesFromSmallestToLargest", All_ShouldListFourSizesFromSmallestToLargest),
            ("Normalize_WhenUnknown_ShouldReturnNull", Normalize_WhenUnknown_ShouldReturnNull),
            ("Effective_WhenNothingChosen_ShouldBeMedium", Effective_WhenNothingChosen_ShouldBeMedium));

        void Css_WhenCodeGiven_ShouldReturnInvariantFactor()
        {
            var fautes = new List<string>();
            foreach (var (code, expected) in Css_WhenCodeGiven_ShouldReturnInvariantFactorCases)
            {
                try { Check(code, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({code}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? code, string expected)
            {
                Assert.That(DisplayScales.Css(code), Is.EqualTo(expected));
            }
        }

        void All_ShouldListFourSizesFromSmallestToLargest() =>
            Assert.That(DisplayScales.All.Select(DisplayScales.Factor), Is.EqualTo(new[] { 0.9, 1.0, 1.1, 1.2 }));

        void Normalize_WhenUnknown_ShouldReturnNull() => Assert.That(DisplayScales.Normalize("huge"), Is.Null);

        void Effective_WhenNothingChosen_ShouldBeMedium() => Assert.That(DisplayScales.Effective(null), Is.EqualTo(DisplayScales.Medium));
    }
}
