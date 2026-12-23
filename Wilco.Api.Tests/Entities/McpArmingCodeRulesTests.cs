using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>4-digit code entered in Claude Code to arm a key: pure core.</summary>
[TestFixture]
public sealed class McpArmingCodeRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly McpArmingCodePending Pending = new("0123456789abcdef0123456789abcdef", 42, 7, "dev-jules", "4821", Now.AddMinutes(2));

    [Test]
    public void Answer_WhenTheCodeIsRight_ShouldGrantOnce()
    {
        var (outcome, kept) = McpArmingCodeRules.Answer(Pending, 7, "dev-jules", " 48 21", Now, 3);
        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(McpArmingCodeOutcome.Granted));
            Assert.That(kept, Is.Null, "usage unique : le code est oublié");
        });
    }

    [Test]
    public void Answer_WhenTheCodeIsWrongThreeTimes_ShouldRefuseAtTheThird()
    {
        var (first, kept1) = McpArmingCodeRules.Answer(Pending, 7, "dev-jules", "0000", Now, 3);
        var (second, kept2) = McpArmingCodeRules.Answer(kept1, 7, "dev-jules", "1111", Now, 3);
        var (third, kept3) = McpArmingCodeRules.Answer(kept2, 7, "dev-jules", "4821x", Now, 3);
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(McpArmingCodeOutcome.Wrong));
            Assert.That(McpArmingCodeRules.Left(kept1!, 3), Is.EqualTo(2));
            Assert.That(second, Is.EqualTo(McpArmingCodeOutcome.Wrong));
            Assert.That(third, Is.EqualTo(McpArmingCodeOutcome.TooMany));
            Assert.That(kept3, Is.Null);
        });
    }

    [Test]
    public void Answer_WhenNoTryIsLeft_ShouldRefuseBeforeComparingTheCode()
    {
        var (outcome, kept) = McpArmingCodeRules.Answer(Pending with { Attempts = 3 }, 7, "dev-jules", "4821", Now, 3);

        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(McpArmingCodeOutcome.TooMany));
            Assert.That(kept, Is.Null);
        });
    }

    [Test]
    public void Answer_WhenTheCodeIsExpired_ShouldFallBackEvenWithTheRightCode() =>
        Assert.That(McpArmingCodeRules.Answer(Pending, 7, "dev-jules", "4821", Pending.ExpiresAt, 3).Outcome, Is.EqualTo(McpArmingCodeOutcome.Expired));

    [Test]
    public void Answer_WhenAnotherKeyOrPersonAnswers_ShouldIgnoreItWithoutCountingATry()
    {
        var (otherKey, kept) = McpArmingCodeRules.Answer(Pending, 8, "dev-jules", "4821", Now, 3);
        var (otherPerson, _) = McpArmingCodeRules.Answer(Pending, 7, "dev-autre", "4821", Now, 3);
        Assert.Multiple(() =>
        {
            Assert.That(otherKey, Is.EqualTo(McpArmingCodeOutcome.Unknown));
            Assert.That(otherPerson, Is.EqualTo(McpArmingCodeOutcome.Unknown));
            Assert.That(kept, Is.SameAs(Pending), "rien n'est compté ni oublié");
        });
    }

    [Test]
    public void Answer_WhenThePersonDeclines_ShouldFallBackToTheLink() =>
        Assert.That(McpArmingCodeRules.Answer(Pending, 7, "dev-jules", null, Now, 3).Outcome, Is.EqualTo(McpArmingCodeOutcome.Declined));

    [Test]
    public void ChallengeOf_WhenTheStateIsOursOrNot_ShouldReadOnlyAHexIdentifier() =>
        Assert.Multiple(() =>
        {
            Assert.That(McpArmingCodeRules.ChallengeOf(McpArmingCodeRules.State(Pending.ChallengeId)), Is.EqualTo(Pending.ChallengeId));
            Assert.That(McpArmingCodeRules.ChallengeOf("wilco-arming:"), Is.Null);
            Assert.That(McpArmingCodeRules.ChallengeOf("wilco-arming:../x"), Is.Null);
            Assert.That(McpArmingCodeRules.ChallengeOf("autre:abc"), Is.Null);
            Assert.That(McpArmingCodeRules.ChallengeOf(null), Is.Null);
        });

    [Test]
    public void ToString_WhenAPendingCodeIsLogged_ShouldNeverShowTheCode() =>
        Assert.That(Pending.ToString(), Does.Not.Contain("4821"));
}
