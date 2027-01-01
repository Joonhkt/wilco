using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class ArmingServiceTests
{
    private ManualTimeProvider _Time = null!;
    private ISettingsService _Settings = null!;
    private ArmingService _Arming = null!;

    [SetUp]
    public void SetUp()
    {
        _Time = new ManualTimeProvider(new DateTimeOffset(2026, 9, 30, 10, 0, 0, TimeSpan.Zero));
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Settings.GetInteger(SecuritySettings.JobArmingMaxHours).Returns(24);
        _Settings.GetBoolean(SecuritySettings.ArmingCodeRequired).Returns(true);
        _Settings.GetInteger(SecuritySettings.ArmingCodeSeconds).Returns(120);
        _Settings.GetInteger(SecuritySettings.ArmingCodeAttempts).Returns(3);
        _Arming = new ArmingService(_Time, _Settings);
    }

    // ------------------------------------------------------------------ Arming of the lab

    [Test]
    public void ArmLabo_WhenAWriteIsNotAGestureOfTheLab_ShouldNotCoverIt()
    {
        var datacenter = TestData.Datacenter();
        _Arming.ArmLabo("alice", datacenter);

        bool inLabo, inJob;
        using (_Arming.EnterLabo())
        {
            inLabo = _Arming.IsArmed("alice", datacenter);
            _Arming.HoldForJob("job-labo", "alice", datacenter);
        }

        using (_Arming.EnterJob("job-labo"))
            inJob = _Arming.IsArmed("alice", datacenter);
        var outside = _Arming.IsArmed("alice", datacenter);
        _Arming.HoldForJob("job-autre", "alice", datacenter);
        var shown = (Labo: _Arming.LaboStatus("alice", datacenter).IsArmed, Datacenter: _Arming.Status("alice", datacenter).IsArmed);
        _Arming.Disarm("alice", datacenter);

        Assert.Multiple(() =>
        {
            Assert.That((inLabo, inJob), Is.EqualTo((true, true)), "geste du labo, et l'opération qu'il lance");
            Assert.That(outside, Is.False, "autre VM du même datacenter");
            Assert.That(_Arming.JobArmedUntil("job-autre", "alice", datacenter), Is.Null);
            Assert.That(shown, Is.EqualTo((true, false)));
            Assert.That(_Arming.LaboStatus("alice", datacenter).IsArmed, Is.False, "désarmé partout");
        });
    }

    [Test]
    public void LaboStatus_WhenTheWholeDatacenterIsArmed_ShouldBeArmedToo()
    {
        var datacenter = TestData.Datacenter();
        _Arming.Arm("alice", datacenter);
        Assert.That(_Arming.LaboStatus("alice", datacenter).IsArmed, Is.True);
        _Arming.ArmLabo("bob", datacenter);
        _Arming.Forget(datacenter.Id);
        Assert.That(_Arming.LaboStatus("bob", datacenter).IsArmed, Is.False);
    }

    // ------------------------------------------------------------------ Arming of a job

    [Test]
    public void HoldForJob_WhenThePersonalArmingExpires_ShouldArmOnlyTheJobFlowUntilTheMaximumDuration()
    {
        var datacenter = TestData.Datacenter();
        _Arming.Arm("alice", datacenter);
        _Arming.HoldForJob("job-1", "alice", datacenter);
        _Time.Advance(TimeSpan.FromMinutes(31));

        bool inJob, inOtherJob, afterMax;
        using (_Arming.EnterJob("job-1"))
            inJob = _Arming.IsArmed("alice", datacenter);
        using (_Arming.EnterJob("job-2"))
            inOtherJob = _Arming.IsArmed("alice", datacenter);
        var outside = _Arming.IsArmed("alice", datacenter);
        _Time.Advance(TimeSpan.FromHours(24));
        using (_Arming.EnterJob("job-1"))
            afterMax = _Arming.IsArmed("alice", datacenter);

        Assert.Multiple(() =>
        {
            Assert.That(inJob, Is.True, "le job finit sans réarmer");
            Assert.That(inOtherJob, Is.False, "jamais pour un autre job");
            Assert.That(outside, Is.False, "jamais pour une autre action de la personne");
            Assert.That(afterMax, Is.False, "durée maximale");
        });
    }

    [Test]
    public void ArmedByJobOnly_WhenThePersonIsArmedThenExpires_ShouldNameTheJobOnlyAfterExpiry()
    {
        var datacenter = TestData.Datacenter();
        _Arming.Arm("alice", datacenter);
        _Arming.HoldForJob("job-1", "alice", datacenter);

        string? whileArmed, afterExpiry;
        using (_Arming.EnterJob("job-1"))
        {
            whileArmed = _Arming.ArmedByJobOnly("alice", datacenter);
            _Time.Advance(TimeSpan.FromMinutes(31));
            afterExpiry = _Arming.ArmedByJobOnly("alice", datacenter);
        }

        Assert.Multiple(() =>
        {
            Assert.That(whileArmed, Is.Null);
            Assert.That(afterExpiry, Is.EqualTo("job-1"));
            Assert.That(_Arming.ArmedByJobOnly("alice", datacenter), Is.Null, "hors du flux du job");
        });
    }

    [Test]
    public void ReleaseJob_WhenTheJobEndsOrThePersonDisarms_ShouldDropTheJobArming()
    {
        var datacenter = TestData.Datacenter();
        _Arming.Arm("alice", datacenter);
        _Arming.HoldForJob("job-1", "alice", datacenter);
        _Arming.HoldForJob("job-2", "alice", datacenter);

        _Arming.ReleaseJob("job-1");
        var afterRelease = _Arming.JobArmedUntil("job-1", "alice", datacenter);
        var otherBeforeDisarm = _Arming.JobArmedUntil("job-2", "alice", datacenter);
        _Arming.Disarm("alice", datacenter);

        Assert.Multiple(() =>
        {
            Assert.That(afterRelease, Is.Null);
            Assert.That(otherBeforeDisarm, Is.EqualTo(_Time.GetUtcNow() + TimeSpan.FromHours(24)));
            Assert.That(_Arming.JobArmedUntil("job-2", "alice", datacenter), Is.Null, "désarmer coupe aussi les jobs");
        });
    }

    [Test]
    public void HoldForJob_WhenCalledAgainWhileThePersonIsStillArmed_ShouldKeepTheEndCountedFromTheLaunch()
    {
        var datacenter = TestData.Datacenter();
        _Arming.Arm("alice", datacenter);
        _Arming.HoldForJob("job-1", "alice", datacenter);
        var atLaunch = _Arming.JobArmedUntil("job-1", "alice", datacenter);
        _Time.Advance(TimeSpan.FromMinutes(20));
        _Arming.HoldForJob("job-1", "alice", datacenter);

        Assert.That(_Arming.JobArmedUntil("job-1", "alice", datacenter), Is.EqualTo(atLaunch));
    }

    [Test]
    public void HoldForJob_WhenAResumedJobRunsItsNextStep_ShouldKeepTheResumeDeadline()
    {
        var datacenter = TestData.Datacenter();
        var until = _Time.GetUtcNow().AddHours(1);
        _Arming.HoldForResumedJob("job-1", "alice", datacenter, until);
        _Arming.Arm("alice", datacenter);
        _Arming.HoldForJob("job-1", "alice", datacenter);

        Assert.That(_Arming.JobArmedUntil("job-1", "alice", datacenter), Is.EqualTo(until));
    }

    [Test]
    public void HoldForResumedJob_WhenTheDeadlineIsAheadOrPast_ShouldHoldUntilItOrNothing()
    {
        var datacenter = TestData.Datacenter();

        _Arming.HoldForResumedJob("job-1", "alice", datacenter, _Time.GetUtcNow().AddHours(2));
        _Arming.HoldForResumedJob("job-2", "alice", datacenter, _Time.GetUtcNow().AddMinutes(-1));

        Assert.Multiple(() =>
        {
            Assert.That(_Arming.JobArmedUntil("job-1", "alice", datacenter), Is.EqualTo(_Time.GetUtcNow().AddHours(2)));
            Assert.That(_Arming.JobArmedUntil("job-2", "alice", datacenter), Is.Null);
            Assert.That(_Arming.JobArmedUntil("job-1", "bob", datacenter), Is.Null, "propre à la personne");
        });
    }

    // ------------------------------------------------------------------ Code to copy back

    [Test]
    public void Challenge_WhenProduction_ShouldGiveFourDigitsValidForTheSettingDuration()
    {
        var challenge = _Arming.Challenge("alice", TestData.Datacenter());

        Assert.Multiple(() =>
        {
            Assert.That(challenge.Required, Is.True);
            Assert.That(challenge.Code, Does.Match($"^[0-9]{{{ArmingCode.Length}}}$"));
            Assert.That(challenge.ChallengeId, Is.Not.Empty);
            Assert.That(challenge.ExpiresAt, Is.EqualTo(_Time.GetUtcNow().AddSeconds(120)));
        });
    }

    [Test]
    public void VerifyCode_WhenRightCode_ShouldAcceptItOnlyOnce()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);

        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, Copy(challenge)));
        Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
    }

    [Test]
    public void VerifyCode_WhenTypedWithSpaces_ShouldAcceptIt()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);

        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = $" {challenge.Code} " }));
    }

    [Test]
    public void VerifyCode_WhenTypedOnAzertyWithoutShift_ShouldAcceptIt()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);
        var azerty = string.Concat(challenge.Code!.Select(d => "à&é\"'(-è_ç"[d - '0']));

        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = azerty }));
    }

    [Test]
    public void VerifyCode_WhenWrongCode_ShouldRefuseAndKeepTheCodeForTheRemainingAttempts()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);

        var error = Assert.Throws<ApiException>(() => _Arming.VerifyCode("alice", dc, Wrong(challenge)))!;

        Assert.Multiple(() =>
        {
            Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ArmingCodeWrong));
            Assert.That(error.Message, Does.Contain((3 - 1).ToString(CultureInfo.InvariantCulture)));
            Assert.That(error.Message, Does.Not.Contain(challenge.Code!));
        });
        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, Copy(challenge)));
    }

    [Test]
    public void VerifyCode_WhenThirdError_ShouldForgetTheCode()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Wrong(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeWrong));
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Wrong(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeWrong));
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Wrong(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeExpired));
            // The right code is no longer of any use: a new one must be requested.
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
        });
    }

    [Test]
    public void VerifyCode_WhenOneAttemptIsAllowed_ShouldForgetTheCodeAtTheFirstError()
    {
        _Settings.GetInteger(SecuritySettings.ArmingCodeAttempts).Returns(1);
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Wrong(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeExpired));
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
        });
    }

    [Test]
    public void VerifyCode_WhenExpired_ShouldRefuseAndForgetTheCode()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);
        _Time.Advance(TimeSpan.FromSeconds(121));

        Assert.Multiple(() =>
        {
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeExpired));
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
        });
    }

    // Withdrawn code (expired, replaced by a more recent one): the reason is given, never "copy back the code".
    [Test]
    public void VerifyCode_WhenTheCodeWasRetired_ShouldSayWhy()
    {
        var dc = TestData.Datacenter();
        var expired = _Arming.Challenge("alice", dc);
        _Time.Advance(TimeSpan.FromSeconds(121));
        Refusal(() => _Arming.VerifyCode("alice", dc, Copy(expired)));
        var replaced = _Arming.Challenge("alice", dc);
        _Arming.Challenge("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(Message(() => _Arming.VerifyCode("alice", dc, Copy(expired))), Is.EqualTo(Messages.Error_Arming_CodeOutdated));
            Assert.That(Message(() => _Arming.VerifyCode("alice", dc, Copy(replaced))), Is.EqualTo(Messages.Error_Arming_CodeReplaced));
            Assert.That(Message(() => _Arming.VerifyCode("alice", dc, new ArmRequest())), Is.EqualTo(Messages.Error_Arming_CodeRequired));
        });
    }

    // Code drawn for a specific request: refused for another (without counting an error), accepted for its own.
    [Test]
    public void VerifyCode_WhenThePurposeDiffers_ShouldRefuseAndKeepTheCode()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", [dc], "mandat:1:reboot");

        Assert.Multiple(() =>
        {
            Assert.That(Message(() => _Arming.VerifyCode("alice", dc, Copy(challenge), "mandat:1:reboot,start")), Is.EqualTo(Messages.Error_Arming_CodeMismatch));
            Assert.That(Message(() => _Arming.VerifyCode("alice", dc, Copy(challenge))), Is.EqualTo(Messages.Error_Arming_CodeMismatch));
            Assert.That(Message(() => _Arming.VerifyCode("alice", dc, Copy(challenge), "mandat:1:x")), Is.EqualTo(Messages.Error_Arming_CodeMismatch));
        });
        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, Copy(challenge), "mandat:1:reboot"));
    }

    [Test]
    public void VerifyCode_WhenJustBeforeExpiry_ShouldAcceptTheCode()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);
        _Time.Advance(TimeSpan.FromSeconds(119));

        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, Copy(challenge)));
    }

    [Test]
    public void VerifyCode_WhenCodeOfAnotherPersonOrDatacenter_ShouldRefuse()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(Refusal(() => _Arming.VerifyCode("bob", dc, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", TestData.Datacenter("dc2"), Copy(challenge))),
                Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
        });
        // Other people's attempts consumed nothing: the code stays valid for its person and its datacenter.
        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, Copy(challenge)));
    }

    [Test]
    public void Challenge_WhenTwoDatacenters_ShouldGiveOneCodeThatArmsEachOnce()
    {
        var (from, to) = (TestData.Datacenter(), TestData.Datacenter("dc2"));
        var challenge = _Arming.Challenge("alice", [from, to]);

        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", from, Copy(challenge)));
        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", to, Copy(challenge)));
        Assert.That(Refusal(() => _Arming.VerifyCode("alice", to, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired), "usage unique");
    }

    [Test]
    public void Challenge_WhenTwoDatacentersAndOneInTest_ShouldAskTheCodeForTheOtherOnly()
    {
        var (test, production) = (TestData.Datacenter("dc1", DatacenterProtection.Test), TestData.Datacenter("dc2"));

        Assert.Multiple(() =>
        {
            Assert.That(_Arming.Challenge("alice", [test, test]).Required, Is.False);
            var challenge = _Arming.Challenge("alice", [test, production]);
            Assert.That(challenge.Required, Is.True);
            Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", production, Copy(challenge)));
        });
    }

    [Test]
    public void VerifyCode_WhenNoCodeSent_ShouldRequireOne()
    {
        var dc = TestData.Datacenter();
        _Arming.Challenge("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, null)), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, new ArmRequest())), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
        });
    }

    [Test]
    public void Challenge_WhenAskedAgain_ShouldReplaceThePreviousCode()
    {
        var dc = TestData.Datacenter();
        var first = _Arming.Challenge("alice", dc);
        var second = _Arming.Challenge("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(second.ChallengeId, Is.Not.EqualTo(first.ChallengeId));
            Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Copy(first))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
        });
        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, Copy(second)));
    }

    [Test]
    public void Challenge_WhenSettingDisabled_ShouldGiveNoCodeAndArmWithoutOne()
    {
        _Settings.GetBoolean(SecuritySettings.ArmingCodeRequired).Returns(false);
        var dc = TestData.Datacenter();

        var challenge = _Arming.Challenge("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(challenge.Required, Is.False);
            Assert.That(challenge.Code, Is.Null);
            Assert.That(challenge.ChallengeId, Is.Null);
        });
        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, null));
    }

    [Test]
    public void Challenge_WhenTestDatacenter_ShouldGiveNoCode()
    {
        var dc = TestData.Datacenter(protection: DatacenterProtection.Test);

        Assert.That(_Arming.Challenge("alice", dc).Required, Is.False);
        Assert.DoesNotThrow(() => _Arming.VerifyCode("alice", dc, null));
    }

    [Test]
    public void Forget_WhenCodePending_ShouldDropIt()
    {
        var dc = TestData.Datacenter();
        var challenge = _Arming.Challenge("alice", dc);

        _Arming.Forget(dc.Id);

        Assert.That(Refusal(() => _Arming.VerifyCode("alice", dc, Copy(challenge))), Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
    }

    private static ArmRequest Copy(ArmingChallengeDto challenge) => new() { ChallengeId = challenge.ChallengeId, Code = challenge.Code };

    // Last digit shifted by 1: always wrong, whatever the code length.
    private static ArmRequest Wrong(ArmingChallengeDto challenge) => new()
    {
        ChallengeId = challenge.ChallengeId,
        Code = challenge.Code![..^1] + (char)('0' + (challenge.Code[^1] - '0' + 1) % 10)
    };

    private static string Refusal(Action verify) => Assert.Throws<ApiException>(() => verify())!.Code;

    private static string Message(Action verify) => Assert.Throws<ApiException>(() => verify())!.Message;

    // ------------------------------------------------------------------ Armement

    [Test]
    public void IsArmed_WhenTestDatacenter_ShouldBeArmedByDefault()
    {
        var status = _Arming.Status("alice", TestData.Datacenter(protection: DatacenterProtection.Test));
        Assert.Multiple(() =>
        {
            Assert.That(status.IsArmed, Is.True);
            Assert.That(status.ArmedByDefault, Is.True);
        });
    }

    [Test]
    public void IsArmed_WhenProductionNotArmed_ShouldBeLocked() =>
        Assert.That(_Arming.IsArmed("alice", TestData.Datacenter()), Is.False);

    [Test]
    public void Arm_ShouldBePersonal()
    {
        var dc = TestData.Datacenter();
        _Arming.Arm("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(_Arming.IsArmed("alice", dc), Is.True);
            Assert.That(_Arming.IsArmed("bob", dc), Is.False);
            Assert.That(_Arming.IsArmed("alice", TestData.Datacenter("dc2")), Is.False);
        });
    }

    [Test]
    public void Arm_ShouldExpireAfterTtl()
    {
        var dc = TestData.Datacenter();
        var status = _Arming.Arm("alice", dc);
        Assert.That(status.ArmedUntil, Is.EqualTo(_Time.GetUtcNow().AddMinutes(30)));

        _Time.Advance(TimeSpan.FromMinutes(29));
        Assert.That(_Arming.IsArmed("alice", dc), Is.True);

        _Time.Advance(TimeSpan.FromMinutes(2));
        Assert.That(_Arming.IsArmed("alice", dc), Is.False);
    }

    [Test]
    public void Disarm_AndForget_ShouldLockAgain()
    {
        var dc = TestData.Datacenter();
        _Arming.Arm("alice", dc);
        _Arming.Disarm("alice", dc);
        Assert.That(_Arming.IsArmed("alice", dc), Is.False);

        _Arming.Arm("bob", dc);
        _Arming.Forget(dc.Id);
        Assert.That(_Arming.IsArmed("bob", dc), Is.False);
    }

    // ------------------------------------------------------------------ Extension by a job

    [Test]
    public void KeepArmed_WhenArmed_ShouldExtendFromNow()
    {
        var dc = TestData.Datacenter();
        _Arming.Arm("alice", dc);
        _Time.Advance(TimeSpan.FromMinutes(20));

        _Arming.KeepArmed("alice", dc);

        Assert.That(_Arming.Status("alice", dc).ArmedUntil, Is.EqualTo(_Time.GetUtcNow().AddMinutes(30)));
    }

    [Test]
    public void KeepArmed_WhenNotArmedOrExpired_ShouldNeverArm()
    {
        var dc = TestData.Datacenter();
        _Arming.KeepArmed("alice", dc);
        _Arming.Arm("bob", dc);
        _Time.Advance(TimeSpan.FromMinutes(31));

        _Arming.KeepArmed("bob", dc);

        Assert.Multiple(() =>
        {
            Assert.That(_Arming.IsArmed("alice", dc), Is.False);
            Assert.That(_Arming.IsArmed("bob", dc), Is.False);
        });
    }

    [Test]
    public void KeepArmed_WhenDisarmedWhileExtending_ShouldLeaveTheDatacenterLocked()
    {
        var time = new InterleavingTimeProvider(_Time.GetUtcNow());
        var arming = new ArmingService(time, _Settings);
        var dc = TestData.Datacenter();
        arming.Arm("alice", dc);
        // Disarm slipped between the read of the arming and its extension (a job is running while the person disarms).
        time.OnNextRead = () => arming.Disarm("alice", dc);

        arming.KeepArmed("alice", dc);

        Assert.That(arming.IsArmed("alice", dc), Is.False);
    }

    [Test]
    public void Status_WhenReArmedWhileTheOldArmingIsCleared_ShouldKeepTheNewArming()
    {
        var time = new InterleavingTimeProvider(_Time.GetUtcNow());
        var arming = new ArmingService(time, _Settings);
        var dc = TestData.Datacenter();
        arming.Arm("alice", dc);
        time.Now += TimeSpan.FromMinutes(31);
        // Another tab rereads the state (expired arming) while the person rearms: the new arming must not be erased.
        time.OnNextRead = () => arming.Arm("alice", dc);

        arming.Status("alice", dc);

        Assert.That(arming.IsArmed("alice", dc), Is.True);
    }

    [Test]
    public void KeepArmed_WhenForgottenWhileExtending_ShouldLeaveTheDatacenterLocked()
    {
        var time = new InterleavingTimeProvider(_Time.GetUtcNow());
        var arming = new ArmingService(time, _Settings);
        var dc = TestData.Datacenter();
        arming.Arm("alice", dc);
        // Datacenter switched to production (or deleted) during a job: its armings are forgotten at that exact moment.
        time.OnNextRead = () => arming.Forget(dc.Id);

        arming.KeepArmed("alice", dc);

        Assert.That(arming.IsArmed("alice", dc), Is.False);
    }

    [Test]
    public void HoldForScheduledJob_WhenThePersonalArmingIsGone_ShouldStillArmTheJobForItsOwnWritesOnly()
    {
        var pbs = TestData.Datacenter("pbs1");
        _Arming.HoldForScheduledJob("planner", "alice", pbs);
        bool Armed(string user) => _Arming.IsArmed(user, pbs);

        bool outside = Armed("alice");
        bool inside;
        using (_Arming.EnterJob("planner"))
            inside = Armed("alice");
        bool otherPerson;
        using (_Arming.EnterJob("planner"))
            otherPerson = Armed("bob");
        _Arming.ReleaseJob("planner");
        bool released;
        using (_Arming.EnterJob("planner"))
            released = Armed("alice");

        Assert.Multiple(() =>
        {
            Assert.That(outside, Is.False, "hors du job");
            Assert.That(inside, Is.True, "dans le job");
            Assert.That(otherPerson, Is.False, "autre personne");
            Assert.That(released, Is.False, "job terminé");
        });
    }

    [Test]
    public async Task HoldForJob_WhenAChildJobStartsFromAHeldJob_ShouldPassTheHoldToTheChildOnly()
    {
        var dc = TestData.Datacenter();
        _Arming.Arm("alice", dc);
        _Arming.HoldForJob("planner", "alice", dc);
        _Time.Advance(TimeSpan.FromMinutes(31));

        // The scheduler's job launches the package update (another job) an hour later: the personal arming has expired.
        var (child, otherUser) = await Task.Run(async () =>
        {
            using var parent = _Arming.EnterJob("planner");
            return await Task.Run(() =>
            {
                using var scope = _Arming.EnterJob("packages");
                _Arming.HoldForJob("packages", "alice", dc);
                _Arming.HoldForJob("packages", "bob", dc);
                return (_Arming.IsArmed("alice", dc), _Arming.IsArmed("bob", dc));
            });
        });
        var orphan = await Task.Run(() =>
        {
            using var scope = _Arming.EnterJob("orphan");
            _Arming.HoldForJob("orphan", "alice", dc);
            return _Arming.IsArmed("alice", dc);
        });

        Assert.Multiple(() =>
        {
            Assert.That(child, Is.True, "le job enfant garde l'armement du job parent");
            Assert.That(otherUser, Is.False, "jamais pour une autre personne");
            Assert.That(orphan, Is.False, "un job sans parent armé ne garde rien");
        });
    }

    [Test]
    public async Task HoldForJob_WhenThePersonalArmingExpires_ShouldStillArmTheJobAndOnlyIt()
    {
        var dc = TestData.Datacenter();
        _Arming.Arm("alice", dc);
        _Arming.HoldForJob("job1", "alice", dc);
        _Time.Advance(TimeSpan.FromMinutes(31));

        var inJob = await Task.Run(() =>
        {
            using var scope = _Arming.EnterJob("job1");
            return _Arming.IsArmed("alice", dc);
        });
        var otherJob = await Task.Run(() =>
        {
            using var scope = _Arming.EnterJob("job2");
            return _Arming.IsArmed("alice", dc);
        });
        var outside = _Arming.IsArmed("alice", dc);
        _Arming.ReleaseJob("job1");
        var released = await Task.Run(() =>
        {
            using var scope = _Arming.EnterJob("job1");
            return _Arming.IsArmed("alice", dc);
        });

        Assert.Multiple(() =>
        {
            Assert.That(inJob, Is.True, "le job écrit encore");
            Assert.That(otherJob, Is.False);
            Assert.That(outside, Is.False, "la personne n'est plus armée pour le reste");
            Assert.That(released, Is.False, "rendu à la fin du job");
        });
    }

    [Test]
    public async Task HoldForJob_WhenDisarmedOrNeverArmed_ShouldKeepNothing()
    {
        var dc = TestData.Datacenter();
        _Arming.HoldForJob("job1", "bob", dc);
        _Arming.Arm("alice", dc);
        _Arming.HoldForJob("job2", "alice", dc);
        _Arming.Disarm("alice", dc);

        var (bob, alice) = await Task.Run(() =>
        {
            using (_Arming.EnterJob("job1"))
            {
                var b = _Arming.IsArmed("bob", dc);
                using (_Arming.EnterJob("job2"))
                    return (b, _Arming.IsArmed("alice", dc));
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(bob, Is.False, "jamais armé : rien à garder");
            Assert.That(alice, Is.False, "un désarmement retire aussi l'armement du job");
        });
    }

    // ------------------------------------------------------------------ Approval of an MCP tool

    [Test]
    public void EnterToolGrant_WhenInsideOrAfterTheScope_ShouldArmThatPersonAndDatacenterOnlyInsideIt()
    {
        var dc = TestData.Datacenter();
        var other = TestData.Datacenter("dc2");
        bool inside, otherPerson, otherDatacenter;
        using (_Arming.EnterToolGrant("alice", dc, _Time.GetUtcNow().AddMinutes(15)))
        {
            inside = _Arming.IsArmed("alice", dc);
            otherPerson = _Arming.IsArmed("bob", dc);
            otherDatacenter = _Arming.IsArmed("alice", other);
        }

        Assert.Multiple(() =>
        {
            Assert.That(inside, Is.True);
            Assert.That(otherPerson, Is.False);
            Assert.That(otherDatacenter, Is.False);
            Assert.That(_Arming.IsArmed("alice", dc), Is.False, "hors de l'outil : jamais armé, la personne dans l'interface non plus");
        });
    }

    [Test]
    public void EnterToolGrant_WhenTheGrantEndsOrTheDatacenterIsDisarmedOrForgotten_ShouldStopArming()
    {
        var dc = TestData.Datacenter();
        bool afterEnd, afterDisarm, afterForget;
        using (_Arming.EnterToolGrant("alice", dc, _Time.GetUtcNow().AddMinutes(1)))
        {
            _Time.Advance(TimeSpan.FromMinutes(2));
            afterEnd = _Arming.IsArmed("alice", dc);
        }

        using (_Arming.EnterToolGrant("alice", dc, _Time.GetUtcNow().AddMinutes(15)))
        {
            _Arming.Disarm("alice", dc);
            afterDisarm = _Arming.IsArmed("alice", dc);
        }

        using (_Arming.EnterToolGrant("alice", dc, _Time.GetUtcNow().AddMinutes(15)))
        {
            _Arming.Forget(dc.Id);
            afterForget = _Arming.IsArmed("alice", dc);
        }

        Assert.Multiple(() =>
        {
            Assert.That(afterEnd, Is.False, "fin de l'accord");
            Assert.That(afterDisarm, Is.False, "désarmer coupe aussi l'agent");
            Assert.That(afterForget, Is.False);
        });
    }

    [Test]
    public void HoldForJob_WhenLaunchedUnderAToolGrant_ShouldKeepTheJobArmedAfterTheTool()
    {
        var dc = TestData.Datacenter();
        using (_Arming.EnterToolGrant("alice", dc, _Time.GetUtcNow().AddMinutes(15)))
            _Arming.HoldForJob("job-mcp", "alice", dc);

        bool inJob;
        using (_Arming.EnterJob("job-mcp"))
            inJob = _Arming.IsArmed("alice", dc);

        Assert.Multiple(() =>
        {
            Assert.That(inJob, Is.True, "le job lancé par l'outil garde l'accord jusqu'à sa fin");
            Assert.That(_Arming.IsArmed("alice", dc), Is.False);
        });
    }

    /// <summary>Frozen clock that runs an action on the next read: slips one operation into the middle of another.</summary>
    private sealed class InterleavingTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public Action? OnNextRead { get; set; }

        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow()
        {
            var action = OnNextRead;
            OnNextRead = null;
            action?.Invoke();
            return Now;
        }
    }
}
