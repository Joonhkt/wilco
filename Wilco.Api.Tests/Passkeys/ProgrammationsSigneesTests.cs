using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Schedules signed by passkey: refused without proof, proof of the right nature, run refused without arming anything.</summary>
[TestFixture]
public sealed class ProgrammationsSigneesTests
{
    private static readonly AppUser _Alice = new("oid-alice", "alice@example.com", ["Admin"], null, null);
    private ISettingsService _Settings = null!;
    private IPasskeyService _Passkeys = null!;
    private IArmingService _Arming = null!;
    private DatacenterRecord _Prod = null!;

    [SetUp]
    public void SetUp()
    {
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        _Passkeys = Substitute.For<IPasskeyService>();
        _Arming = Substitute.For<IArmingService>();
        _Prod = TestData.Datacenter("dc-prod") with { Protection = DatacenterProtection.Production };
    }

    [Test]
    public void EnsureAllowed_WhenPasskeyProductionAndNotSigned_ShouldRefuse()
    {
        var ex = Assert.Throws<ApiException>(() => PasskeyScheduling.EnsureAllowed(_Prod, _Settings));

        Assert.That(ex!.Message, Is.EqualTo(Messages.Error_Passkey_NoSchedule));
    }

    [Test]
    public void EnsureAllowed_WhenSigned_ShouldStandForArming() =>
        Assert.That(PasskeyScheduling.EnsureAllowed(_Prod, _Settings, signed: true), Is.True);

    [Test]
    public void EnsureAllowed_WhenTestDatacenterOrModeOff_ShouldLeaveUsualArming()
    {
        var test = _Prod with { Protection = DatacenterProtection.Test };
        var off = Substitute.For<ISettingsService>();

        Assert.Multiple(() =>
        {
            Assert.That(PasskeyScheduling.EnsureAllowed(test, _Settings), Is.False);
            Assert.That(PasskeyScheduling.EnsureAllowed(_Prod, off), Is.False);
        });
    }

    [Test]
    public async Task SignAsync_WhenProofSignedForAnotherKind_ShouldRefuse()
    {
        _Passkeys.SignJobAsync(_Alice, "dc-prod", Arg.Any<PasskeyResponseRequest>(), Arg.Any<CancellationToken>()).Returns(Preuve("jeton:abc"));

        var ex = await RefusAsync(() =>
            PasskeyScheduling.SignAsync(_Passkeys, _Settings, _Prod, _Alice, new PasskeyResponseRequest { ChallengeId = "c", Response = "r" }, "plan", CancellationToken.None));

        Assert.That(ex.Message, Is.EqualTo(Messages.Error_Passkey_NoSchedule));
    }

    [Test]
    public async Task SignAsync_WhenModeOffOrNoProof_ShouldSignNothing()
    {
        var off = Substitute.For<ISettingsService>();

        Assert.Multiple(async () =>
        {
            Assert.That(await PasskeyScheduling.SignAsync(_Passkeys, off, _Prod, _Alice, new PasskeyResponseRequest { ChallengeId = "c" }, "plan", CancellationToken.None), Is.Null);
            Assert.That(await PasskeyScheduling.SignAsync(_Passkeys, _Settings, _Prod, _Alice, null, "plan", CancellationToken.None), Is.Null);
        });
        await _Passkeys.DidNotReceiveWithAnyArgs().SignJobAsync(default!, default!, default!, default);
    }

    [Test]
    public async Task RearmAsync_WhenConnectorRefuses_ShouldFailLockedAndArmNothing()
    {
        _Passkeys.RearmJobAsync("plan:12", "oid-alice", "plan-run:x", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(CodesPasskey.PorteeDepassee);

        var ex = await RefusAsync(() =>
            PasskeyScheduling.RearmAsync(_Passkeys, _Arming, "plan:12", _Alice, _Prod, "plan-run:x", DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(ex.Message, Does.Contain(PasskeyRefusalTexts.Of(CodesPasskey.PorteeDepassee)));
            _Arming.DidNotReceiveWithAnyArgs().HoldForScheduledJob(default!, default!, default!);
        });
    }

    [Test]
    public async Task RearmAsync_WhenConnectorAccepts_ShouldHoldOnlyThisRunFlow()
    {
        _Passkeys.RearmJobAsync("plan:12", "oid-alice", "plan-run:x", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns((string?)null);

        await PasskeyScheduling.RearmAsync(_Passkeys, _Arming, "plan:12", _Alice, _Prod, "plan-run:x", DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);

        _Arming.Received(1).HoldForScheduledJob("plan-run:x", "oid-alice", _Prod);
    }

    private static async Task<ApiException> RefusAsync(Func<Task> appel)
    {
        try
        {
            await appel();
        }
        catch (ApiException ex)
        {
            return ex;
        }

        Assert.Fail("refus attendu");
        return null!;
    }

    private static PreuvePortee Preuve(string reference) =>
        new(new PorteePasskey("local", "dc-prod", "oid-alice", ["1113"], ["qemu/104"], 1, DateTimeOffset.UtcNow.AddDays(1), reference), "ZA", "{}", "{}");
}
