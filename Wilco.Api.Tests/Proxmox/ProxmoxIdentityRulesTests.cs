using Wilco.Connecteur.Identite;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Proxmox identities per person.</summary>
[TestFixture]
public sealed class ProxmoxIdentityRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private const int RotationDays = 90;
    private static readonly long _expire = _now.AddDays(RotationDays).ToUnixTimeSeconds();

    private static ProxmoxIdentityWish Entra(string oid, string upn, string? profile = "OperateurInfra", bool active = true) =>
        new(ProxmoxPersonKind.Entra, oid, upn, profile, active);

    private static ProxmoxActualUser User(string id, string? comment, string[]? groups = null, bool enabled = true, params string[] tokens) =>
        new(id, comment, enabled, groups ?? ["wilco-operateur-infra"], tokens.Select(t => new ProxmoxActualToken(t, _expire)).ToList());

    private static IReadOnlyList<ProxmoxIdentityAction> Plan(ProxmoxIdentityWish[] wishes, params ProxmoxActualUser[] actual) =>
        ProxmoxIdentityRules.Plan(wishes, actual, _now, RotationDays);

    // ---------------------------------------------------------------- noms

    [TestCase(ProxmoxPersonKind.Entra, "Jules@example.net", "jules@example.net@wilco")]
    [TestCase(ProxmoxPersonKind.Local, "Admin", "local~admin@wilco")]
    [TestCase(ProxmoxPersonKind.Directory, "jdupont", "ldap~jdupont@wilco")]
    public void UserId_WhenLoginIsUsable_ShouldReturnLowercaseNameInRealmWilco(ProxmoxPersonKind kind, string login, string expected)
    {
        Assert.That(ProxmoxIdentityRules.UserId(kind, login), Is.EqualTo(expected));
    }

    [TestCase(ProxmoxPersonKind.Entra, null)]
    [TestCase(ProxmoxPersonKind.Entra, "  ")]
    [TestCase(ProxmoxPersonKind.Entra, "sans-arobase")]
    [TestCase(ProxmoxPersonKind.Entra, "a b@x.example.com")]
    [TestCase(ProxmoxPersonKind.Local, "a:b")]
    [TestCase(ProxmoxPersonKind.Local, "a/b")]
    [TestCase(ProxmoxPersonKind.Directory, "a!b")]
    public void UserId_WhenLoginIsUnusable_ShouldReturnNull(ProxmoxPersonKind kind, string? login)
    {
        Assert.That(ProxmoxIdentityRules.UserId(kind, login), Is.Null);
    }

    [Test]
    public void UserId_WhenSameLoginFromDifferentSources_ShouldGiveDifferentNames()
    {
        var names = new[] { ProxmoxPersonKind.Entra, ProxmoxPersonKind.Local, ProxmoxPersonKind.Directory }
            .Select(k => ProxmoxIdentityRules.UserId(k, "jules@x.example.com")).ToList();
        Assert.That(names, Is.Unique);
    }

    [Test]
    public void TokenId_WhenAutoToken_ShouldBeUserBangAuto()
    {
        Assert.That(ProxmoxIdentityRules.TokenId("jules@example.net@wilco", ProxmoxIdentityRules.AutoToken), Is.EqualTo("jules@example.net@wilco!auto"));
    }

    [TestCase("AdminInfra", "wilco-admin-infra")]
    [TestCase("LectureInfra", "wilco-lecture-infra")]
    [TestCase("OperateurClient", "wilco-operateur-client")]
    [TestCase("Developpeur", "wilco-developpeur")]
    [TestCase("Opérateur Été 2", "wilco-operateur-ete-2")]
    [TestCase("  Direction ", "wilco-direction")]
    public void GroupFor_WhenProfileWrites_ShouldBeWilcoPrefixedSlug(string profile, string expected)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxIdentityRules.GroupFor(profile), Is.EqualTo(expected));
            Assert.That(ProxmoxIdentityRules.IsGroupAllowed(expected), Is.True);
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("Bloque")]
    [TestCase("bloque")]
    [TestCase("!!!")]
    public void GroupFor_WhenProfileGivesNoIdentity_ShouldReturnNull(string? profile)
    {
        Assert.That(ProxmoxIdentityRules.GroupFor(profile), Is.Null);
    }

    [TestCase("administrators")]
    [TestCase("Administrator")]
    [TestCase("pve-admins")]
    [TestCase("wilco-")]
    [TestCase("WILCO-x")]
    [TestCase("wilco-a b")]
    [TestCase("wilco-a/b")]
    [TestCase(null)]
    public void IsGroupAllowed_WhenNotAWilcoGroup_ShouldRefuse(string? group)
    {
        Assert.That(ProxmoxIdentityRules.IsGroupAllowed(group), Is.False);
    }

    [Test]
    public void TokenExpire_WhenRotationGiven_ShouldBeNowPlusRotation()
    {
        Assert.That(ProxmoxIdentityRules.TokenExpire(_now, 90), Is.EqualTo(_now.AddDays(90).ToUnixTimeSeconds()));
    }

    [Test]
    public void TokenExpire_WhenRotationIsZero_ShouldThrowRatherThanCreateEndlessToken()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProxmoxIdentityRules.TokenExpire(_now, 0));
    }

    // ---------------------------------------------------------------- plan: creation

    [Test]
    public void Plan_WhenPersonIsNew_ShouldCreateUserWithOneGroupOidCommentAndTwoTokens()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net")]);

        Assert.That(plan, Has.Count.EqualTo(3));
        Assert.Multiple(() =>
        {
            Assert.That(plan[0].Kind, Is.EqualTo(ProxmoxIdentityActionKind.CreateUser));
            Assert.That(plan[0].UserId, Is.EqualTo("jules@example.net@wilco"));
            Assert.That(plan[0].Realm, Is.EqualTo("wilco"));
            Assert.That(plan[0].Group, Is.EqualTo("wilco-operateur-infra"));
            Assert.That(plan[0].Comment, Is.EqualTo("oid-1"));
            Assert.That(plan.Skip(1).Select(a => a.Kind), Is.All.EqualTo(ProxmoxIdentityActionKind.CreateToken));
            Assert.That(plan.Skip(1).Select(a => a.TokenName), Is.EqualTo(new[] { "wilco", "auto" }));
            Assert.That(plan.Skip(1).Select(a => a.Privsep), Is.All.EqualTo(0));
            Assert.That(plan.Skip(1).Select(a => a.TokenExpire), Is.All.EqualTo(_expire));
        });
    }

    [Test]
    public void Plan_WhenLocalAndDirectoryPeopleAreNew_ShouldCreateThemWithTheirOwnKeyAsComment()
    {
        var plan = Plan([
            new ProxmoxIdentityWish(ProxmoxPersonKind.Local, "local:42", "admin", "AdminInfra", true),
            new ProxmoxIdentityWish(ProxmoxPersonKind.Directory, "ldap:uid=jd", "jd", "SupportClient", true)
        ]);

        var creates = plan.Where(a => a.Kind == ProxmoxIdentityActionKind.CreateUser).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(creates.Select(a => a.UserId), Is.EqualTo(new[] { "local~admin@wilco", "ldap~jd@wilco" }));
            Assert.That(creates.Select(a => a.Comment), Is.EqualTo(new[] { "local:42", "ldap:uid=jd" }));
            Assert.That(creates.Select(a => a.Group), Is.EqualTo(new[] { "wilco-admin-infra", "wilco-support-client" }));
        });
    }

    // ---------------------------------------------------------------- plan: nothing to do, repairs

    [Test]
    public void Plan_WhenProxmoxAlreadyMatches_ShouldDoNothing()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net")], User("jules@example.net@wilco", "oid-1", null, true, "wilco", "auto"));
        Assert.That(plan, Is.Empty);
    }

    [Test]
    public void Plan_WhenAUserOfAnotherRealmExists_ShouldIgnoreIt()
    {
        var plan = Plan([], User("root@pam", null, ["administrators"], true, "wilco"), User("ops@pve", null, []));
        Assert.That(plan, Is.Empty);
    }

    [Test]
    public void Plan_WhenATokenIsMissing_ShouldCreateOnlyThatToken()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net")], User("jules@example.net@wilco", "oid-1", null, true, "wilco"));

        Assert.That(plan, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(plan[0].Kind, Is.EqualTo(ProxmoxIdentityActionKind.CreateToken));
            Assert.That(plan[0].TokenName, Is.EqualTo("auto"));
        });
    }

    // Datacenter moved to another connector (or come back): this one's vault does not have the secret, the token is remade.
    [Test]
    public void Plan_WhenThisVaultLacksATokenSecret_ShouldRecreateOnlyThatToken()
    {
        var plan = ProxmoxIdentityRules.Plan([Entra("oid-1", "jules@example.net")],
            [User("jules@example.net@wilco", "oid-1", null, true, "wilco", "auto")], _now, RotationDays, (_, token) => token.Name != "wilco");

        Assert.That(plan.Select(a => (a.Kind, a.TokenName)), Is.EqualTo(new[]
        {
            (ProxmoxIdentityActionKind.DeleteToken, (string?)"wilco"), (ProxmoxIdentityActionKind.CreateToken, "wilco")
        }));
    }

    [TestCase("s", null, 100L, true)]
    [TestCase("s", "100", 100L, true)]
    [TestCase("s", "99", 100L, false)]
    [TestCase(null, "100", 100L, false)]
    [TestCase("", null, 100L, false)]
    public void SecretHeld_WhenVaultAndProxmoxAreCompared_ShouldKeepOnlyASecretOfTheSameToken(string? secret, string? recorded, long actual, bool expected)
    {
        Assert.That(ProxmoxIdentityRules.SecretHeld(secret, recorded, actual), Is.EqualTo(expected));
    }

    [Test]
    public void Plan_WhenUserIsDisabledButWanted_ShouldEnableIt()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net")], User("jules@example.net@wilco", "oid-1", null, false, "wilco", "auto"));
        Assert.That(plan.Select(a => a.Kind), Is.EqualTo(new[] { ProxmoxIdentityActionKind.EnableUser }));
    }

    // ---------------------------------------------------------------- changement de profil

    [Test]
    public void Plan_WhenProfileChanges_ShouldGiveOnlyTheNewGroupAndNoNewToken()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net", "SupportClient")], User("jules@example.net@wilco", "oid-1", ["wilco-operateur-infra"], true, "wilco", "auto"));

        Assert.That(plan, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(plan[0].Kind, Is.EqualTo(ProxmoxIdentityActionKind.UpdateGroup));
            Assert.That(plan[0].Group, Is.EqualTo("wilco-support-client"));
        });
    }

    [Test]
    public void Plan_WhenUserHasSeveralGroups_ShouldReplaceThemWithTheSingleWantedOne()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net")],
            User("jules@example.net@wilco", "oid-1", ["wilco-operateur-infra", "administrators"], true, "wilco", "auto"));

        Assert.That(plan.Single().Group, Is.EqualTo("wilco-operateur-infra"));
        Assert.That(plan.Single().Kind, Is.EqualTo(ProxmoxIdentityActionKind.UpdateGroup));
    }

    // ---------------------------------------------------------------- retraits

    [TestCase(false, "OperateurInfra")]
    [TestCase(true, "Bloque")]
    [TestCase(true, null)]
    public void Plan_WhenPersonIsDisabledOrBlockedOrWithoutProfile_ShouldDeleteTokensThenTheUser(bool active, string? profile)
    {
        var plan = Plan([Entra("oid-1", "jules@example.net", profile, active)], User("jules@example.net@wilco", "oid-1", null, true, "wilco", "auto"));

        Assert.That(plan.Select(a => (a.Kind, a.TokenName)), Is.EqualTo(new[]
        {
            (ProxmoxIdentityActionKind.DeleteToken, (string?)"wilco"),
            (ProxmoxIdentityActionKind.DeleteToken, "auto"),
            (ProxmoxIdentityActionKind.DeleteUser, null)
        }));
    }

    [Test]
    public void Plan_WhenMemberHasLeftTheGroup_ShouldDeleteTokensAndTheUser()
    {
        var plan = Plan([], User("jules@example.net@wilco", "oid-1", null, true, "wilco", "auto"));

        Assert.Multiple(() =>
        {
            Assert.That(plan.Select(a => a.Kind), Is.EqualTo(new[]
            {
                ProxmoxIdentityActionKind.DeleteToken, ProxmoxIdentityActionKind.DeleteToken, ProxmoxIdentityActionKind.DeleteUser
            }));
            Assert.That(plan.Select(a => a.Kind), Does.Not.Contain(ProxmoxIdentityActionKind.CreateUser));
        });
    }

    [Test]
    public void Plan_WhenLeaverIsAlreadyDisabledWithoutTokens_ShouldStillDeleteTheUser()
    {
        var plan = Plan([], User("jules@example.net@wilco", "oid-1", null, false));
        Assert.That(plan.Select(a => a.Kind), Is.EqualTo(new[] { ProxmoxIdentityActionKind.DeleteUser }));
    }

    [Test]
    public void Plan_WhenUpnChanges_ShouldCreateNewUserAndRetireTheOldOne()
    {
        var plan = Plan([Entra("oid-1", "jules@nouveau.example.com")], User("jules@example.net@wilco", "oid-1", null, true, "wilco", "auto"));

        Assert.Multiple(() =>
        {
            Assert.That(plan.Where(a => a.UserId == "jules@nouveau.example.com@wilco").Select(a => a.Kind),
                Is.EqualTo(new[] { ProxmoxIdentityActionKind.CreateUser, ProxmoxIdentityActionKind.CreateToken, ProxmoxIdentityActionKind.CreateToken }));
            Assert.That(plan.Where(a => a.UserId == "jules@example.net@wilco").Select(a => a.Kind),
                Is.EqualTo(new[] { ProxmoxIdentityActionKind.DeleteToken, ProxmoxIdentityActionKind.DeleteToken, ProxmoxIdentityActionKind.DeleteUser }));
            Assert.That(plan.Count(a => a.Kind == ProxmoxIdentityActionKind.CreateUser && a.Comment == "oid-1"), Is.EqualTo(1));
        });
    }

    // ---------------------------------------------------------------- refus

    [Test]
    public void Plan_WhenNameIsTakenByAnotherPerson_ShouldRefuseAndTouchNothing()
    {
        var plan = Plan([Entra("oid-2", "jules@example.net")], User("jules@example.net@wilco", "oid-1", null, true, "wilco", "auto"));

        Assert.That(plan.Where(a => a.UserId == "jules@example.net@wilco").Select(a => (a.Kind, a.Reason)),
            Is.EqualTo(new[] { (ProxmoxIdentityActionKind.Refuse, ProxmoxIdentityRefusal.OwnedByAnotherPerson) }));
    }

    [Test]
    public void Plan_WhenRealmUserHasNoOriginId_ShouldRefuseOnceAndNotCreateOverIt()
    {
        var plan = Plan([Entra("oid-2", "jules@example.net")], User("jules@example.net@wilco", null, null, true, "wilco"));

        Assert.That(plan.Select(a => (a.Kind, a.Reason)), Is.EqualTo(new[] { (ProxmoxIdentityActionKind.Refuse, ProxmoxIdentityRefusal.UnknownUser) }));
    }

    [Test]
    public void Plan_WhenRealmUserWasNotCreatedByWilco_ShouldAlertWithoutChangingIt()
    {
        var plan = Plan([], User("intrus@wilco", null, ["administrators"], true, "wilco"));
        Assert.That(plan.Select(a => (a.Kind, a.Reason)), Is.EqualTo(new[] { (ProxmoxIdentityActionKind.Refuse, ProxmoxIdentityRefusal.UnknownUser) }));
    }

    [Test]
    public void Plan_WhenSamePersonAppearsTwice_ShouldRefuseAndNotCreate()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net"), Entra("oid-1", "jules@example.net", "SupportClient")]);
        Assert.That(plan.Select(a => (a.Kind, a.Reason)), Is.EqualTo(new[] { (ProxmoxIdentityActionKind.Refuse, ProxmoxIdentityRefusal.Duplicate) }));
    }

    [Test]
    public void Plan_WhenTwoPeopleGiveTheSameProxmoxName_ShouldCreateOnlyTheFirst()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net"), Entra("oid-2", "JULES@example.net")]);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Count(a => a.Kind == ProxmoxIdentityActionKind.CreateUser), Is.EqualTo(1));
            Assert.That(plan.Single(a => a.Kind == ProxmoxIdentityActionKind.CreateUser).Comment, Is.EqualTo("oid-1"));
            Assert.That(plan.Single(a => a.Kind == ProxmoxIdentityActionKind.Refuse).Reason, Is.EqualTo(ProxmoxIdentityRefusal.Duplicate));
        });
    }

    [Test]
    public void Plan_WhenLoginIsUnusable_ShouldRefuse()
    {
        var plan = Plan([Entra("oid-1", "pas d'upn")]);
        Assert.That(plan.Select(a => (a.Kind, a.Reason)), Is.EqualTo(new[] { (ProxmoxIdentityActionKind.Refuse, ProxmoxIdentityRefusal.UnusableLogin) }));
    }

    [Test]
    public void Plan_WhenProfileHasNoUsableGroupName_ShouldRefuse()
    {
        var plan = Plan([Entra("oid-1", "jules@example.net", "???")]);
        Assert.That(plan.Select(a => (a.Kind, a.Reason)), Is.EqualTo(new[] { (ProxmoxIdentityActionKind.Refuse, ProxmoxIdentityRefusal.UnusableProfile) }));
    }

    [Test]
    public void Plan_WhenAnyActionIsPlanned_ShouldNeverTargetAGroupOutsideWilco()
    {
        var plan = Plan([Entra("oid-1", "a@x.example.com", "AdminInfra"), Entra("oid-2", "b@x.example.com", "Direction"), Entra("oid-3", "c@x.example.com", "Mon rôle perso")]);

        var groups = plan.Where(a => a.Group is not null).Select(a => a.Group).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(groups, Is.Not.Empty);
            Assert.That(groups, Is.All.Matches<string>(g => ProxmoxIdentityRules.IsGroupAllowed(g)));
        });
    }

    [Test]
    public void Plan_WhenRotationIsInvalid_ShouldThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProxmoxIdentityRules.Plan([], [], _now, 0));
    }

    // ---------------------------------------------------------------- group checks

    [Test]
    public void AuditGroups_WhenGroupsAreClean_ShouldReturnNoIssue()
    {
        var issues = ProxmoxIdentityRules.AuditGroups([
            new ProxmoxActualGroup("wilco-operateur-infra", ["jules@x.example.com@wilco"], ["VM.PowerMgmt", "VM.Audit", "Datastore.Audit"]),
            new ProxmoxActualGroup("administrators", ["root@pam"], ["Administrator"])
        ]);

        Assert.That(issues, Is.Empty);
    }

    [Test]
    public void AuditGroups_WhenMemberIsOutsideRealmWilco_ShouldReportForeignMember()
    {
        var issues = ProxmoxIdentityRules.AuditGroups([new ProxmoxActualGroup("wilco-support-client", ["jules@x.example.com@wilco", "root@pam"], ["VM.Audit"])]);

        Assert.That(issues.Select(i => (i.Group, i.Kind, i.Detail)), Is.EqualTo(new[] { ("wilco-support-client", ProxmoxGroupIssueKind.ForeignMember, "root@pam") }));
    }

    [TestCase("Permissions.Modify")]
    [TestCase("Sys.Modify")]
    [TestCase("Administrator")]
    public void AuditGroups_WhenAclCarriesAForbiddenPrivilege_ShouldReportIt(string privilege)
    {
        var issues = ProxmoxIdentityRules.AuditGroups([new ProxmoxActualGroup("wilco-operateur-infra", [], ["VM.Audit", privilege])]);

        Assert.That(issues.Select(i => (i.Kind, i.Detail)), Is.EqualTo(new[] { (ProxmoxGroupIssueKind.ForbiddenPrivilege, privilege) }));
    }

    // ---------------------------------------------------------------- accepted accounts, rotation, profiles

    [TestCase("wilco-systeme", "wilco-systeme@wilco")]
    [TestCase("wilco-labo", "wilco-labo@wilco")]
    [TestCase("wilco-modeles", "wilco-modeles@wilco")]
    public void UserId_WhenAssumedAccount_ShouldGiveItsFixedName(string login, string expected)
    {
        Assert.That(ProxmoxIdentityRules.UserId(ProxmoxPersonKind.Assumed, login), Is.EqualTo(expected));
    }

    [Test]
    public void UserId_WhenAssumedLoginIsNotOneOfThe3_ShouldReturnNull()
    {
        Assert.That(ProxmoxIdentityRules.UserId(ProxmoxPersonKind.Assumed, "wilco-autre"), Is.Null);
    }

    [Test]
    public void AssumedWishes_ShouldMatchTheAccountsTheWriteChoiceUses()
    {
        // The token of a system write is looked up under these names (JetonEcriture): the two lists must never diverge.
        var wanted = ProxmoxIdentityRules.AssumedWishes().Select(w => ProxmoxIdentityRules.UserId(w.Kind, w.Login)).ToList();
        var used = new[] { "system", "system:labo", "system:modeles" }.Select(JetonEcriture.AssumedUser).ToList();
        Assert.That(wanted, Is.EquivalentTo(used));
    }

    [Test]
    public void Plan_WhenAssumedAccountsAreMissing_ShouldCreateEachWithItsOwnGroupAndOneToken()
    {
        var plan = Plan([.. ProxmoxIdentityRules.AssumedWishes()]);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Where(a => a.Kind == ProxmoxIdentityActionKind.CreateUser).Select(a => (a.UserId, a.Group)), Is.EquivalentTo(new[]
            {
                ("wilco-systeme@wilco", "wilco-systeme"), ("wilco-labo@wilco", "wilco-labo"), ("wilco-modeles@wilco", "wilco-modeles")
            }));
            Assert.That(plan.Where(a => a.Kind == ProxmoxIdentityActionKind.CreateToken).Select(a => a.TokenName), Is.All.EqualTo("wilco"));
            Assert.That(plan.Count(a => a.Kind == ProxmoxIdentityActionKind.CreateToken), Is.EqualTo(3));
        });
    }

    [Test]
    public void Plan_WhenAssumedAccountsAreAlreadyThere_ShouldDoNothing()
    {
        var wishes = ProxmoxIdentityRules.AssumedWishes().ToArray();
        var actual = wishes.Select(w => new ProxmoxActualUser(ProxmoxIdentityRules.UserId(w.Kind, w.Login)!, w.ExternalId, true,
            [ProxmoxIdentityRules.GroupFor(w.Profile)!], [new ProxmoxActualToken("wilco", _expire)])).ToArray();

        Assert.That(Plan(wishes, actual), Is.Empty, "les comptes assumés ne sont jamais retirés tant que Wilco les veut");
    }

    [Test]
    public void Plan_WhenATokenEndsWithinTheLastSixthOfItsLifetime_ShouldReplaceItBeforeItExpires()
    {
        var soon = _now.AddDays(10).ToUnixTimeSeconds();
        var user = new ProxmoxActualUser("jules@x.example.com@wilco", "oid-1", true, ["wilco-operateur-infra"],
            [new ProxmoxActualToken("wilco", soon), new ProxmoxActualToken("auto", _expire)]);

        var plan = Plan([Entra("oid-1", "jules@x.example.com")], user);

        Assert.That(plan.Select(a => a.ToString()), Is.EqualTo(new[] { "DeleteToken jules@x.example.com@wilco!wilco", "CreateToken jules@x.example.com@wilco!wilco" }),
            "seul le jeton proche de sa fin est remplacé, le suivant (auto) reste");
        Assert.That(plan[1].TokenExpire, Is.EqualTo(_expire));
    }

    [Test]
    public void Plan_WhenATokenHasNoEnd_ShouldReplaceItWithAnExpiringOne()
    {
        var user = new ProxmoxActualUser("jules@x.example.com@wilco", "oid-1", true, ["wilco-operateur-infra"],
            [new ProxmoxActualToken("wilco", 0), new ProxmoxActualToken("auto", _expire)]);

        Assert.That(Plan([Entra("oid-1", "jules@x.example.com")], user).Select(a => a.Kind),
            Is.EqualTo(new[] { ProxmoxIdentityActionKind.DeleteToken, ProxmoxIdentityActionKind.CreateToken }));
    }

    [Test]
    public void Plan_WhenTokensAreFarFromTheirEnd_ShouldNotRotate()
    {
        var user = User("jules@x.example.com@wilco", "oid-1", null, true, "wilco", "auto");

        Assert.That(Plan([Entra("oid-1", "jules@x.example.com")], user), Is.Empty);
    }

    [Test]
    public void Plan_WhenTheProfileChanges_ShouldChangeOnlyTheGroupAndKeepTheTokens()
    {
        var user = User("jules@x.example.com@wilco", "oid-1", ["wilco-lecture-infra"], true, "wilco", "auto");

        var plan = Plan([Entra("oid-1", "jules@x.example.com", "AdminInfra")], user);

        Assert.That(plan.Select(a => a.ToString()), Is.EqualTo(new[] { "UpdateGroup jules@x.example.com@wilco [wilco-admin-infra]" }), "aucun nouveau jeton, aucun nouveau secret");
    }
}
