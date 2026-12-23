using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Arming requests of a key on a PBS or a client, and code entered in Claude Code: tool approval honored by the
///     PBS veto, rule of who can give the code (the arming of the key's person must cover the request).
/// </summary>
[TestFixture]
public sealed class TokenArmingTargetTests
{
    [Test]
    public void PbsVeto_WhenAToolGrantIsActive_ShouldAllowOnlyThatGestureUntilItEnds()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        var arming = new ArmingService(time, settings);
        var pbs = TestData.Datacenter("pbs-prod");
        var other = TestData.Datacenter("pbs-autre");
        const string key = "dev-jules#jeton:7";

        bool inGrant, otherServer, otherKey;
        using (arming.EnterToolGrant(key, pbs, time.GetUtcNow().AddMinutes(15)))
        {
            inGrant = arming.IsArmed(key, pbs);
            otherServer = arming.IsArmed(key, other);
            otherKey = arming.IsArmed("dev-jules#jeton:8", pbs);
        }

        var afterTheCall = arming.IsArmed(key, pbs);
        bool afterTheEnd;
        using (arming.EnterToolGrant(key, pbs, time.GetUtcNow().AddMinutes(15)))
        {
            time.Advance(TimeSpan.FromMinutes(16));
            afterTheEnd = arming.IsArmed(key, pbs);
        }

        Assert.Multiple(() =>
        {
            Assert.That(inGrant, Is.True, "le veto du PBS (IsArmed) honore l'accord pendant l'appel de l'outil");
            Assert.That(otherServer, Is.False, "un autre serveur PBS reste fermé");
            Assert.That(otherKey, Is.False, "une autre clé reste fermée");
            Assert.That(afterTheCall, Is.False, "hors de l'appel de l'outil, rien n'est armé");
            Assert.That(afterTheEnd, Is.False, "accord échu : fermé");
        });
    }

    [Test]
    public void OwnerCode_WhenHerArmingDoesNotCoverTheVm_ShouldNotBeOffered()
    {
        var datacenter = TestData.Datacenter("dc-prod");
        var row = new TokenArmingRequestRow
        {
            TokenName = "claude", OwnerId = "dev-jules", OwnerLogin = "jules@example.com", DatacenterId = datacenter.Id, DatacenterName = datacenter.Name,
            Gestures = TokenArmingRules.Start, VmIds = "101", VmNames = "web"
        };
        var guests = new Dictionary<int, GuestSummary> { [101] = new() { DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, VmId = 101, Name = "web", Pool = "b" } };
        AccessScope Pool(string pool) =>
            AccessScope.Of([new AccessGrant(Capabilities.Arming, ScopeType.Pool, AccessRules.PoolScopeId(datacenter.Id, pool), null)], Capabilities.Arming);

        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingService.GrantDenied(row, datacenter, guests, Pool("a")), Is.Not.Null, "pool « a » seulement : pas de code pour une VM du pool « b »");
            Assert.That(TokenArmingService.GrantDenied(row, datacenter, guests, Pool("b")), Is.Null, "son pool : le code peut être donné");
            Assert.That(TokenArmingService.GrantDenied(row, datacenter, guests, AccessScope.Nothing), Is.Not.Null);
        });
    }
}
