using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OperationNumberSequenceSearchTests
{
    [TestCase("12345", "%-12345")]
    [TestCase(" 104 ", "%-104")]
    [TestCase("0104", "%-104")]
    [TestCase("42", null, TestName = "SequenceLikePattern_WhenTooShort_ShouldBeNull")]
    [TestCase("26B-12345", null)]
    [TestCase("abc123", null)]
    [TestCase("1234567890", null)]
    public void SequenceLikePattern_WhenText_ShouldGiveTheShortFormEndingOrNull(string text, string? expected) =>
        Assert.That(OperationNumber.SequenceLikePattern(text), Is.EqualTo(expected));

    [Test]
    public void MatchesSequence_WhenStoredIsFullOrShort_ShouldMatchOnlyTheWholeSequence()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OperationNumber.MatchesSequence("11131.26B-12345", "12345"), Is.True);
            Assert.That(OperationNumber.MatchesSequence("26B-12345", "12345"), Is.True);
            Assert.That(OperationNumber.MatchesSequence("26B-112345", "12345"), Is.False, "fin du n° seulement, pas un morceau");
            Assert.That(OperationNumber.MatchesSequence(null, "12345"), Is.False);
        });
    }
}
