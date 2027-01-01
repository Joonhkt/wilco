using System.Reflection;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using ModelContextProtocol.Protocol;
using Wilco.Api.Mcp;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Arming codes entered in the MCP client: wrong attempts count against the key (a new code does not reset them) and the
///     prompt announces a duration never longer than the real validity.
/// </summary>
[TestFixture]
public sealed class McpArmingCodesTests
{
    private const long Token = 7;
    private const string User = "user-7";

    private ManualTimeProvider _Time = null!;
    private ISettingsService _Settings = null!;

    [SetUp]
    public void SetUp()
    {
        _Time = new ManualTimeProvider(new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero));
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(SecuritySettings.ArmingCodeAttempts).Returns(3);
        _Settings.GetInteger(SecuritySettings.ArmingCodeSeconds).Returns(120);
        _Settings.GetInteger(SecuritySettings.ArmingCodeDayAttempts).Returns(10);
    }

    /// <summary>A key whose owner arms often, or that waits for the end of each block, does not get endless tries at a 4-digit code.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void Answer_WhenWrongCodesArePacedOverTheDay_ShouldStopTheKeyAtTheDailyCap(bool rightCodeBetween)
    {
        var codes = new McpArmingCodes(_Settings, _Time);
        var wrong = 0;
        for (var request = 1; request <= 40 && !codes.KeyBarred(Token); request++)
        {
            var code = codes.Start(Request(request), Token, User);
            for (var i = 0; i < 2; i++)
            {
                if (codes.Answer(code.ChallengeId, Token, User, Wrong(code.Code), _Time.GetUtcNow().AddMinutes(10)).Outcome is McpArmingCodeOutcome.Wrong or McpArmingCodeOutcome.TooMany)
                    wrong++;
            }

            if (rightCodeBetween)
                codes.Answer(code.ChallengeId, Token, User, code.Code, _Time.GetUtcNow().AddMinutes(10));
            _Time.Advance(TimeSpan.FromMinutes(11));
        }

        var barred = codes.KeyBarred(Token);
        _Time.Advance(TimeSpan.FromHours(24));

        Assert.Multiple(() =>
        {
            Assert.That(barred, Is.True, $"{wrong} codes faux acceptés dans la journée");
            Assert.That(wrong, Is.EqualTo(10));
            Assert.That(codes.KeyBarred(Token + 1), Is.False, "une autre clé n'est pas touchée");
            Assert.That(codes.KeyBarred(Token), Is.False, "le lendemain, la clé retrouve ses essais");
        });
    }

    [Test]
    public void Start_WhenKeyAlreadyFailedMaxAttempts_ShouldRefuseNewCode()
    {
        var codes = new McpArmingCodes(_Settings, _Time);
        var expiry = _Time.GetUtcNow().AddMinutes(10);
        var first = codes.Start(Request(1), Token, User);
        var one = codes.Answer(first.ChallengeId, Token, User, Wrong(first.Code), expiry).Outcome;
        var two = codes.Answer(first.ChallengeId, Token, User, Wrong(first.Code), expiry).Outcome;

        // New tool call: a new code, but the two wrong attempts remain counted against the key.
        var second = codes.Start(Request(1), Token, User);
        var three = codes.Answer(second.ChallengeId, Token, User, Wrong(second.Code), expiry).Outcome;

        Assert.Multiple(() =>
        {
            Assert.That(new[] { one, two }, Is.All.EqualTo(McpArmingCodeOutcome.Wrong));
            Assert.That(three, Is.EqualTo(McpArmingCodeOutcome.TooMany), "3 essais faux au total pour la clé, pas 3 par code");
            Assert.That(codes.KeyBarred(Token), Is.True, "plus de nouveau code pour cette clé, même pour une autre demande");
            Assert.That(codes.KeyBarred(Token + 1), Is.False, "une autre clé n'est pas touchée");
        });
    }

    [Test]
    public void Answer_WhenTheKeyRanOutOfTriesOnAnotherRequest_ShouldRefuseEvenTheRightCode()
    {
        var codes = new McpArmingCodes(_Settings, _Time);
        var expiry = _Time.GetUtcNow().AddMinutes(10);
        // Two requests opened before any attempt: two codes pending.
        var first = codes.Start(Request(1), Token, User);
        var second = codes.Start(Request(2), Token, User);
        for (var i = 0; i < 3; i++)
            codes.Answer(first.ChallengeId, Token, User, Wrong(first.Code), expiry);

        var (outcome, _) = codes.Answer(second.ChallengeId, Token, User, second.Code, expiry);

        Assert.That(outcome, Is.EqualTo(McpArmingCodeOutcome.TooMany), "clé à bout d'essais : même le bon code d'une autre demande n'accorde rien");
    }

    [Test]
    public void Start_WhenTheBarHasEnded_ShouldCountFromZeroAgain()
    {
        var codes = new McpArmingCodes(_Settings, _Time);
        var expiry = _Time.GetUtcNow().AddMinutes(10);
        for (var i = 0; i < 3; i++)
        {
            var code = codes.Start(Request(1), Token, User);
            codes.Answer(code.ChallengeId, Token, User, Wrong(code.Code), expiry);
        }

        _Time.Advance(TimeSpan.FromMinutes(11));
        var fresh = codes.Start(Request(2), Token, User);

        Assert.Multiple(() =>
        {
            Assert.That(codes.KeyBarred(Token), Is.False);
            Assert.That(fresh.Attempts, Is.Zero);
        });
    }

    [Test]
    public void Answer_WhenTheRightCodeFollowsAWrongOne_ShouldGrantAndForgetTheKeysFailures()
    {
        var codes = new McpArmingCodes(_Settings, _Time);
        var expiry = _Time.GetUtcNow().AddMinutes(10);
        var first = codes.Start(Request(1), Token, User);
        codes.Answer(first.ChallengeId, Token, User, Wrong(first.Code), expiry);

        var granted = codes.Answer(first.ChallengeId, Token, User, first.Code, expiry).Outcome;
        var next = codes.Start(Request(2), Token, User);

        Assert.Multiple(() =>
        {
            Assert.That(granted, Is.EqualTo(McpArmingCodeOutcome.Granted));
            Assert.That(next.Attempts, Is.Zero);
        });
    }

    [TestCase(45, "45 s")]
    [TestCase(90, "90 s")]
    [TestCase(150, "2 min")]
    [TestCase(600, "10 min")]
    public void Question_WhenValidityIs45Seconds_ShouldNotAnnounceOneMinute(int seconds, string announced)
    {
        _Settings.GetInteger(SecuritySettings.ArmingCodeSeconds).Returns(seconds);
        var codes = new McpArmingCodes(_Settings, _Time);
        var ask = typeof(McpArmingCodeFilter).GetMethod("Ask", BindingFlags.NonPublic | BindingFlags.Static)!;

        var question = (InputRequiredException)ask.Invoke(null, [Request(1), "abc", "", codes])!;
        var text = question.Result.InputRequests![McpArmingCodeRules.InputKey].ElicitationParams!.Message;

        Assert.That(text, Does.Contain($"({announced})").Or.Contain($"{announced})"), "jamais plus long que la validité réelle");
        if (seconds < 120)
            Assert.That(text, Does.Not.Contain("1 min"));
    }

    private static TokenArmingRequestDto Request(long id) =>
        new() { Id = id, TokenName = "clé-ia", Summary = "Démarrer web1", DatacenterName = "prod", ExpiresAt = DateTimeOffset.MaxValue };

    private static string Wrong(string code) => code == "0000" ? "1111" : "0000";
}
