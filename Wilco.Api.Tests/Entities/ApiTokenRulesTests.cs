using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ApiTokenRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);

    /// <summary>Allowed addresses checked against the real address, calls counted over a sliding 24 h.</summary>
    [Test]
    public void ApiTokenLimits_WhenRestrictedOrCalled_ShouldFollowTheRules() => Scenarios.Run(
        ("sans restriction : toute adresse, même inconnue", () =>
        {
            Assert.That(ApiTokenIps.Allows(null, System.Net.IPAddress.Parse("203.0.113.9")), Is.True);
            Assert.That(ApiTokenIps.Allows("", null), Is.True);
        }),
        ("réseau CIDR et adresse seule ; IPv4 vue en IPv6 ; dehors refusé", () =>
        {
            var allowed = ApiTokenIps.Normalize("10.0.0.0/8; 192.168.1.20", out var valid);
            Assert.That(valid, Is.True);
            Assert.That(allowed, Is.EqualTo("10.0.0.0/8, 192.168.1.20"));
            Assert.That(ApiTokenIps.Allows(allowed, System.Net.IPAddress.Parse("10.0.42.2")), Is.True);
            Assert.That(ApiTokenIps.Allows(allowed, System.Net.IPAddress.Parse("::ffff:192.168.1.20")), Is.True);
            Assert.That(ApiTokenIps.Allows(allowed, System.Net.IPAddress.Parse("192.168.1.21")), Is.False);
            Assert.That(ApiTokenIps.Allows(allowed, null), Is.False, "restreint sans adresse connue : refusé");
        }),
        ("entrée illisible : refusée par le validateur", () =>
        {
            Assert.That(ApiTokenValidator.AllowedIps("10.0.0.0/8, poste-de-paul"), Is.Not.Null);
            Assert.That(ApiTokenValidator.AllowedIps("10.0.0.0/33"), Is.Not.Null);
            Assert.That(ApiTokenValidator.AllowedIps(" "), Is.Null);
        }),
        ("appels : 24 h glissantes, les heures plus vieilles oubliées", () =>
        {
            var stored = ApiTokenCalls.Add(null, _Now.AddHours(-30));
            stored = ApiTokenCalls.Add(stored, _Now.AddHours(-23));
            stored = ApiTokenCalls.Add(stored, _Now);
            stored = ApiTokenCalls.Add(stored, _Now.AddMinutes(5));
            Assert.That(ApiTokenCalls.Count(stored, _Now.AddMinutes(5)), Is.EqualTo(3));
            Assert.That(ApiTokenCalls.Count(stored, _Now.AddHours(2)), Is.EqualTo(2));
            Assert.That(ApiTokenCalls.Count("illisible;12:x", _Now), Is.Zero);
        }));

    [Test]
    public void BreakGlassNote_ShouldNeverContradictTheTokenList()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRules.BreakGlassNote([]), Is.EqualTo(BreakGlassTokenNote.NoToken));
            Assert.That(ApiTokenRules.BreakGlassNote([true, true, true]), Is.EqualTo(BreakGlassTokenNote.NoValidToken), "trois jetons expirés listés : « aucun jeton valide »");
            Assert.That(ApiTokenRules.BreakGlassNote([true, false]), Is.EqualTo(BreakGlassTokenNote.None));
        });
    }

    [Test]
    public void Generate_WhenCalledTwice_ShouldGiveTwoWellFormedDifferentTokens()
    {
        var first = ApiTokenRules.Generate();
        var second = ApiTokenRules.Generate();

        Assert.Multiple(() =>
        {
            Assert.That(first, Does.StartWith("wlc_").And.Length.EqualTo(ApiTokenRules.Length));
            Assert.That(ApiTokenRules.IsWellFormed(first), Is.True);
            Assert.That(second, Is.Not.EqualTo(first));
        });
    }

    [Test]
    public void Hash_WhenSameToken_ShouldMatchAndNeverContainTheToken()
    {
        var token = ApiTokenRules.Generate();
        var hash = ApiTokenRules.Hash(token);

        Assert.Multiple(() =>
        {
            Assert.That(hash, Has.Length.EqualTo(64).And.Not.Contains(token[4..]));
            Assert.That(ApiTokenRules.Matches(token, hash), Is.True);
            Assert.That(ApiTokenRules.Matches(ApiTokenRules.Generate(), hash), Is.False);
        });
    }

    [TestCase(null, false)]
    [TestCase("", false)]
    [TestCase("wlc_short", false)]
    [TestCase("abc_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
    [TestCase("wlc_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+/", false)]
    [TestCase("wlc_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA-_", true)]
    [TestCase("xyz_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA-_", false)] // other prefix, refused
    public void IsWellFormed_WhenGivenAValue_ShouldCheckPrefixLengthAndAlphabet(string? token, bool expected)
    {
        Assert.That(ApiTokenRules.IsWellFormed(token), Is.EqualTo(expected));
    }

    [TestCase("Bearer wlc_abc", "wlc_abc")]
    [TestCase("bearer  wlc_abc ", "wlc_abc")]
    [TestCase("Bearer xyz_abc", null)] // other prefix, refused
    [TestCase("Bearer eyJhbGciOi.jwt", null)]
    [TestCase("Basic eHl6Xw==", null)]
    [TestCase(null, null)]
    public void FromAuthorizationHeader_WhenGivenAHeader_ShouldKeepOnlyPersonalTokens(string? header, string? expected)
    {
        Assert.That(ApiTokenRules.FromAuthorizationHeader(header), Is.EqualTo(expected));
    }

    [TestCase("Bearer bad", true)] // wrong token: the refusal is about the token
    [TestCase("Bearer wlc_revoque", true)]
    [TestCase("Bearer eyJhbGciOi.eyJzdWIiOi.c2lnbmF0dXJl", false)] // interface session: "reload the page"
    [TestCase("Bearer ", false)]
    [TestCase("Basic eHl6Xw==", false)]
    [TestCase(null, false)]
    public void IsTokenAttempt_WhenGivenAHeader_ShouldTellATokenCallFromTheInterface(string? header, bool expected)
    {
        Assert.That(ApiTokenRules.IsTokenAttempt(header), Is.EqualTo(expected));
    }

    [Test]
    public void Status_WhenRevokedExpiredOrNot_ShouldTellWhich()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRules.Status(_Now.AddDays(1), null, _Now), Is.EqualTo(ApiTokenStatus.Active));
            Assert.That(ApiTokenRules.Status(_Now, null, _Now), Is.EqualTo(ApiTokenStatus.Expired), "expire à l'instant même");
            Assert.That(ApiTokenRules.Status(_Now.AddDays(-1), null, _Now), Is.EqualTo(ApiTokenStatus.Expired));
            Assert.That(ApiTokenRules.Status(_Now.AddDays(1), _Now.AddHours(-1), _Now), Is.EqualTo(ApiTokenStatus.Revoked));
        });
    }

    [Test]
    public void Scope_WhenLocalAccount_ShouldCarryNoRoleSinceRightsAreReadFromTheDatabase()
    {
        Assert.That(ApiTokenRules.Scope("user:jdoe", [UserRoles.DevOps]), Is.Empty);
    }

    [Test]
    public void Scope_WhenEntraOrDevAccount_ShouldKeepItsRolesWithoutTheInterfaceServiceRole()
    {
        Assert.That(ApiTokenRules.Scope("0000-oid", [UserRoles.DevOps, UserRoles.WilcoWeb, UserRoles.DevOps]),
            Is.EqualTo(new[] { UserRoles.DevOps }));
    }

    [Test]
    public void ShouldTouch_WhenUsedWithinTheInterval_ShouldNotWriteAgain()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRules.ShouldTouch(null, _Now, TimeSpan.FromMinutes(1)), Is.True);
            Assert.That(ApiTokenRules.ShouldTouch(_Now.AddSeconds(-30), _Now, TimeSpan.FromMinutes(1)), Is.False);
            Assert.That(ApiTokenRules.ShouldTouch(_Now.AddMinutes(-2), _Now, TimeSpan.FromMinutes(1)), Is.True);
        });
    }

    [Test]
    public void Days_WhenNotRequested_ShouldTakeTheDefault()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRules.Days(null, 30), Is.EqualTo(30));
            Assert.That(ApiTokenRules.Days(7, 30), Is.EqualTo(7));
        });
    }

    [TestCase("", 30, false)]
    [TestCase("claude", 0, false)]
    [TestCase("claude", 91, false)]
    [TestCase("claude", 90, true)]
    public void Validator_WhenNameOrDaysOutOfBounds_ShouldRefuse(string name, int days, bool valid)
    {
        Assert.That(ApiTokenValidator.Create(new ApiTokenCreateRequest { Name = name }, days, 90) is null, Is.EqualTo(valid));
    }

    [Test]
    public void CreatedToken_ToString_ShouldNeverShowTheSecret()
    {
        var token = ApiTokenRules.Generate();
        var created = new ApiTokenCreatedDto { Token = token, Info = new ApiTokenDto { Id = 3, Name = "claude" } };

        Assert.That(created.ToString(), Does.Not.Contain(token));
    }

    [TestCase("user:42", false, TestName = "FrozenRights_WhenTheAccountIsLocal_ShouldBeReadAgainAtEachCall")]
    [TestCase("local:admin", true, TestName = "FrozenRights_WhenTheAccountIsFromTheConfiguration_ShouldBeFrozenSinceItsRolesAreTakenAtCreation")]
    [TestCase("oidc:abc", false, TestName = "FrozenRights_WhenTheAccountIsOpenId_ShouldBeReadAgainAtEachCall")]
    [TestCase("6f1c2b7e-0000-4000-8000-000000000001", true, TestName = "FrozenRights_WhenTheAccountIsEntra_ShouldBeFrozen")]
    public void FrozenRights_ShouldOnlyFreezeEntraAndConfigurationAccounts(string principalId, bool expected) =>
        Assert.That(ApiTokenRules.FrozenRights(principalId), Is.EqualTo(expected));

    /// <summary>"Renew": same duration as at creation, brought within the account's limits.</summary>
    [TestCase(30, 90, 30)]
    [TestCase(90, 7, 7)]
    [TestCase(0, 90, 1)]
    public void RenewDays_WhenATokenIsRenewed_ShouldKeepItsLengthWithinTheBounds(int days, int maxDays, int expected)
    {
        var created = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);

        Assert.That(ApiTokenRules.RenewDays(created, created.AddDays(days), maxDays), Is.EqualTo(expected));
    }

    [Test]
    public void MaxDaysAndEffectiveExpiry_WhenTheAccountIsEntra_ShouldBeShorterEvenForAnOlderToken()
    {
        var created = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRules.MaxDays("entra-oid", 90, 7), Is.EqualTo(7));
            Assert.That(ApiTokenRules.MaxDays("user:42", 90, 7), Is.EqualTo(90));
            Assert.That(ApiTokenRules.MaxDays("local:admin", 90, 7), Is.EqualTo(7), "compte de la configuration : rôles figés");
            Assert.That(ApiTokenRules.EffectiveExpiry("entra-oid", created, created.AddDays(90), 7), Is.EqualTo(created.AddDays(7)));
            Assert.That(ApiTokenRules.EffectiveExpiry("entra-oid", created, created.AddDays(3), 7), Is.EqualTo(created.AddDays(3)));
            Assert.That(ApiTokenRules.EffectiveExpiry("user:42", created, created.AddDays(90), 7), Is.EqualTo(created.AddDays(90)));
        });
    }

    [TestCase("local:admin", true, TestName = "NoTokens_WhenTheAccountIsFromTheConfiguration_ShouldRefuseTokens")]
    [TestCase("user:3", false, TestName = "NoTokens_WhenTheAccountIsFromTheRightsPage_ShouldAllowTokens")]
    [TestCase("oid-123", false, TestName = "NoTokens_WhenTheAccountIsEntra_ShouldAllowTokens")]
    public void NoTokens_WhenTheAccountKindVaries_ShouldMatch(string principalId, bool expected) =>
        Assert.That(ApiTokenRules.NoTokens(principalId), Is.EqualTo(expected));

    [Test]
    public void EffectiveExpiry_WhenTheAccountIsFromTheConfiguration_ShouldBeExpiredSinceCreation()
    {
        var created = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.That(ApiTokenRules.EffectiveExpiry("local:admin", created, created.AddDays(5), 7), Is.EqualTo(created));
    }

    [Test]
    public void ExpiresInDays_WhenCloseFarOrExpired_ShouldGiveDaysOrNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRules.ExpiresInDays(_Now.AddDays(2).AddHours(1), _Now, 3), Is.EqualTo(3));
            Assert.That(ApiTokenRules.ExpiresInDays(_Now.AddHours(5), _Now, 3), Is.EqualTo(1));
            Assert.That(ApiTokenRules.ExpiresInDays(_Now.AddDays(10), _Now, 3), Is.Null);
            Assert.That(ApiTokenRules.ExpiresInDays(_Now, _Now, 3), Is.Null);
            Assert.That(ApiTokenRules.ExpiresInDays(_Now.AddDays(-1), _Now, 3), Is.Null);
        });
    }

    [TestCase("cle\u0007son", false)]
    [TestCase("cle‮envers", false)]
    [TestCase("cle​cachee", false)]
    [TestCase("Clé de l'équipe 2", true)]
    public void Create_WhenTheNameHoldsAControlOrFormatCharacter_ShouldRefuseIt(string name, bool valid) =>
        Assert.That(ApiTokenValidator.Create(new ApiTokenCreateRequest { Name = name }, 1, 7), valid ? Is.Null : Is.EqualTo(Messages.Validation_ApiTokenName));

    // Joiners (ZWJ of compound emojis, Persian ZWNJ) are written in a real name; only writing direction and control characters are refused.
    [TestCase("famille \U0001F468\u200D\U0001F469\u200D\U0001F467", true)]
    [TestCase("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645", true)]
    [TestCase("cle\u200Egauche", false)]
    [TestCase("cle\u200Fdroite", false)]
    [TestCase("cle\u061Carabe", false)]
    [TestCase("cle\u2066isole", false)]
    [TestCase("cle\u202Aenchasse", false)]
    public void Create_WhenTheNameHoldsAJoinerOrABidiControl_ShouldAcceptOnlyTheJoiner(string name, bool valid) =>
        Assert.That(ApiTokenValidator.Create(new ApiTokenCreateRequest { Name = name }, 1, 7), valid ? Is.Null : Is.EqualTo(Messages.Validation_ApiTokenName));
}
