using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure core of a key's mandate: bounded duration, what it covers, when it lapses.</summary>
[TestFixture]
public sealed class ApiTokenMandateRulesTests
{
    private static readonly IReadOnlyDictionary<string, ObjectGroupDto> _Groups = new Dictionary<string, ObjectGroupDto>
    {
        ["dev"] = new() { Id = "dev", Name = "dev", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Pool, Id = AccessRules.PoolScopeId("dc1", "dev") }] }
    };

    private static readonly IReadOnlyList<AccessGrant> _Dev = ApiTokenMandateRules.GroupGrants(_Groups, "dev");

    private static AccessGrant Pool(string capability) => new(capability, ScopeType.Pool, AccessRules.PoolScopeId("dc1", "dev"), "dev");

    [Test]
    public void Days_WhenAskedBeyondTheMaximum_ShouldKeepTheMaximumAndProposeTheDefault()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenMandateRules.Days(365, 30, 90), Is.EqualTo(90));
            Assert.That(ApiTokenMandateRules.Days(null, 30, 90), Is.EqualTo(30));
            Assert.That(ApiTokenMandateRules.Days(0, 30, 90), Is.EqualTo(1));
        });
    }

    [Test]
    public void Covers_WhenTheVmIsInTheGroupPool_ShouldCoverOnlyItsGestures()
    {
        string[] gestures = [TokenArmingRules.Start];

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenMandateRules.Covers(gestures, _Dev, TokenArmingRules.Start, "dc1", 101, "dev"), Is.True);
            Assert.That(ApiTokenMandateRules.Covers(gestures, _Dev, TokenArmingRules.Stop, "dc1", 101, "dev"), Is.False, "autre geste");
            Assert.That(ApiTokenMandateRules.Covers(gestures, _Dev, TokenArmingRules.Start, "dc1", 102, "prod"), Is.False, "VM d'un autre pool");
            Assert.That(ApiTokenMandateRules.Covers(gestures, _Dev, TokenArmingRules.Start, "dc2", 101, "dev"), Is.False, "autre datacenter");
        });
    }

    // The dialog only offers the groups that step 2 will accept (the person's arming on the whole group).
    [Test]
    public void OfferedGroups_WhenThePersonArmsOnlyOneGroup_ShouldOfferOnlyThatOne()
    {
        var groups = new Dictionary<string, ObjectGroupDto>(_Groups)
        {
            ["dc"] = new() { Id = "dc", Name = "Datacenter", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Datacenter, Id = "dc1" }] }
        };

        var offered = ApiTokenMandateRules.OfferedGroups([Pool(Capabilities.Arming)], groups, ["dev", "dc"]);

        Assert.That(offered, Is.EqualTo(new[] { "dev" }));
    }

    [Test]
    public void Fall_WhenTheGiverLosesTheGestureOrTheArming_ShouldFallAndSayWhat()
    {
        string[] gestures = [TokenArmingRules.Start];
        AccessGrant[] full = [Pool(Capabilities.VmPower), Pool(Capabilities.Arming)];

        var holds = ApiTokenMandateRules.Fall(true, _Dev, full, full, gestures, out _);
        var noArming = ApiTokenMandateRules.Fall(true, _Dev, [Pool(Capabilities.VmPower)], full, gestures, out var whatArming);
        var noGesture = ApiTokenMandateRules.Fall(true, _Dev, [Pool(Capabilities.Arming)], full, gestures, out var whatGesture);
        var keyNarrowed = ApiTokenMandateRules.Fall(true, _Dev, full, [Pool(Capabilities.Arming)], gestures, out _);
        var revoked = ApiTokenMandateRules.Fall(false, _Dev, full, full, gestures, out _);

        Assert.Multiple(() =>
        {
            Assert.That(holds, Is.Null);
            Assert.That((noArming, whatArming), Is.EqualTo(((ApiTokenMandateFall?)ApiTokenMandateFall.GiverLost, ApiTokenMandateRules.ArmingLost)));
            Assert.That((noGesture, whatGesture), Is.EqualTo(((ApiTokenMandateFall?)ApiTokenMandateFall.GiverLost, TokenArmingRules.Start)));
            Assert.That(keyNarrowed, Is.EqualTo(ApiTokenMandateFall.KeyNarrowed));
            Assert.That(revoked, Is.EqualTo(ApiTokenMandateFall.KeyRevoked));
        });
    }

    [Test]
    public void Title_WhenALabelIsMadeToPrecedeAnObject_ShouldReadAsAShortNameOfTheGesture()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenMandateRules.Title("prendre un snapshot de"), Is.EqualTo("Prendre un snapshot"));
            Assert.That(ApiTokenMandateRules.Title("démarrer"), Is.EqualTo("Démarrer"));
            Assert.That(ApiTokenMandateRules.Phrase("restore over"), Is.EqualTo("restore"));
        });

        // None of the suggested actions ends with a linking word, in French or in English.
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach (var language in new[] { "fr", "en" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(language);
                foreach (var gesture in ApiTokenMandateRules.Offered([]))
                    Assert.That(gesture.Label, Does.Not.Match(@"\s(de|du|des|à|sur|dans|vers|la|le|les|un|une|l'|d'|of|to|on|in|for|from|over)$").And.Match(@"^\p{Lu}"), $"{language} {gesture.Id}");
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = before;
        }
    }
}
