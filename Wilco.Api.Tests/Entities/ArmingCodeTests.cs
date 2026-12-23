using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ArmingCodeTests
{
    [Test]
    public void Generate_WhenCalled_ShouldGiveLengthAsciiDigits()
    {
        var codes = Enumerable.Range(0, 50).Select(_ => ArmingCode.Generate()).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(codes, Has.All.Length.EqualTo(ArmingCode.Length));
            Assert.That(codes.All(c => c.All(char.IsAsciiDigit)), Is.True);
            Assert.That(codes.Distinct().Count(), Is.GreaterThan(1));
        });
    }

    [TestCase("4821", "4821")]
    [TestCase(" 48 21 ", "4821")]
    [TestCase("'(\"&", "4531")]
    [TestCase("&é\"'(-è_çà", "1234567890")]
    [TestCase("§!", "68")]
    [TestCase("\uFF14\uFF18\u0662\u0661", "4821")] // full width, then Eastern Arabic digits
    public void Normalize_WhenTyped_ShouldGiveAsciiDigits(string typed, string expected) =>
        Assert.That(ArmingCode.Normalize(typed), Is.EqualTo(expected));

    [TestCase("48a1", "48a1")]
    [TestCase("4?2.", "4?2.")]
    public void Normalize_WhenNotOnlyDigits_ShouldKeepTheOtherCharacters(string typed, string expected) =>
        Assert.That(ArmingCode.Normalize(typed), Is.EqualTo(expected));

    [TestCase("")]
    [TestCase(null)]
    public void Normalize_WhenEmpty_ShouldGiveEmpty(string? typed) =>
        Assert.That(ArmingCode.Normalize(typed), Is.Empty);

    [TestCase("4821", true)]
    [TestCase("'(\"&", true)]
    [TestCase(" 4 8 2 1 ", true)]
    [TestCase("482", false)]
    [TestCase("48210", false)]
    [TestCase("48a1", false)]
    [TestCase(null, false)]
    public void IsComplete_WhenTyped_ShouldNeedExactlyLengthDigits(string? typed, bool expected) =>
        Assert.That(ArmingCode.IsComplete(typed), Is.EqualTo(expected));
}
