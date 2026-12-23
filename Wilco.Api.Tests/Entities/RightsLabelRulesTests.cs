using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Core of the labels of the Permissions page: scopes, spaces, admin removals, password, roles of a row.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class RightsLabelRulesTests
{
    private static AssignmentDto Assign(PrincipalType type, string principal, string profile, ScopeType scope = ScopeType.All, string? scopeId = null, string? label = null) =>
        new() { PrincipalType = type, PrincipalId = principal, Profile = profile, ScopeType = scope, ScopeId = scopeId, ScopeLabel = label };

    private static ExternalPersonDto Person(string id, params string[] linkedGroups) => new()
    {
        Id = id,
        DisplayName = id,
        Groups = [.. linkedGroups.Select(g => new ExternalGroupDto { Key = g, Name = g, LinkedGroupId = g })]
    };

    // A refused page names the right to request (Audit log for /audit), nothing for a set without a function.
    [Test]
    public void FunctionsToAsk_WhenAPageIsRefused_ShouldNameTheFunctionOfItsRoles() =>
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.FunctionsToAsk(UserRoles.ReadAudit), Is.EqualTo(new[] { FunctionCatalog.Find(Capabilities.AuditRead)!.Label }));
            Assert.That(RightsLabelRules.FunctionsToAsk(UserRoles.ReadInventory), Is.EqualTo(new[] { FunctionCatalog.Find(Capabilities.Infrastructure)!.Label }));
            Assert.That(RightsLabelRules.FunctionsToAsk($"{UserRoles.DevOps},{UserRoles.IT}"), Is.Empty);
            Assert.That(RightsLabelRules.FunctionsToAsk(null), Is.Empty);
            Assert.That(RightsLabelRules.FunctionsToAsk(UserRoles.ReadAudit, id => id == Capabilities.AuditRead), Is.Empty, "fonction déjà tenue : rien à demander");
        });

    [Test]
    public void ScopeIcon_WhenEachScope_ShouldGiveItsIcon()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.ScopeIcon(ScopeType.Datacenter), Is.EqualTo("bi-buildings"));
            Assert.That(RightsLabelRules.ScopeIcon(ScopeType.Pool), Is.EqualTo("bi-collection"));
            Assert.That(RightsLabelRules.ScopeIcon(ScopeType.Vm), Is.EqualTo("bi-pc-display"));
            Assert.That(RightsLabelRules.ScopeIcon(ScopeType.Client), Is.EqualTo("bi-person-vcard"));
            Assert.That(RightsLabelRules.ScopeIcon(ScopeType.Labo), Is.EqualTo("bi-flask"));
            Assert.That(RightsLabelRules.ScopeIcon(ScopeType.All), Is.EqualTo("bi-globe2"));
        });
    }

    [Test]
    public void ScopeTypeLabel_WhenEachScope_ShouldGiveItsLabel()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.ScopeTypeLabel(ScopeType.All), Is.EqualTo("Tout"));
            Assert.That(RightsLabelRules.ScopeTypeLabel(ScopeType.Datacenter), Is.EqualTo("Un datacenter"));
            Assert.That(RightsLabelRules.ScopeTypeLabel(ScopeType.Vm), Is.EqualTo("Une VM"));
            Assert.That(RightsLabelRules.ScopeTypeLabel(ScopeType.Labo), Is.EqualTo("Le labo"));
        });
    }

    [Test]
    public void ScopeText_WhenNoLabel_ShouldFallBackOnId()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.ScopeText(Assign(PrincipalType.User, "u", "p", ScopeType.All)), Is.EqualTo("tout"));
            Assert.That(RightsLabelRules.ScopeText(Assign(PrincipalType.User, "u", "p", ScopeType.Datacenter, "dc1", "Paris")), Is.EqualTo("datacenter · Paris"));
            Assert.That(RightsLabelRules.ScopeText(Assign(PrincipalType.User, "u", "p", ScopeType.Pool, "web")), Is.EqualTo("pool web"));
            Assert.That(RightsLabelRules.ScopeText(Assign(PrincipalType.User, "u", "p", ScopeType.Vm, "101")), Is.EqualTo("VM 101"));
            Assert.That(RightsLabelRules.ScopeText(Assign(PrincipalType.User, "u", "p", ScopeType.Client, "c1", "Acme")), Is.EqualTo("client · Acme"));
        });
    }

    [Test]
    public void ScopeChip_WhenNamed_ShouldGiveNameOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.ScopeChip(Assign(PrincipalType.User, "u", "p", ScopeType.Datacenter, "dc1", "Paris")), Is.EqualTo("Paris"));
            Assert.That(RightsLabelRules.ScopeChip(Assign(PrincipalType.User, "u", "p", ScopeType.Client, "c1")), Is.EqualTo("c1"));
            Assert.That(RightsLabelRules.ScopeChip(Assign(PrincipalType.User, "u", "p", ScopeType.Labo)), Is.EqualTo("labo"));
        });
    }

    [Test]
    public void GrantScopeText_WhenAllOrLaboOrNamed_ShouldGiveShortText()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.GrantScopeText(new AccessGrant("x", ScopeType.All, null, null)), Is.EqualTo("tout"));
            Assert.That(RightsLabelRules.GrantScopeText(new AccessGrant("x", ScopeType.Labo, null, null)), Is.EqualTo("labo"));
            Assert.That(RightsLabelRules.GrantScopeText(new AccessGrant("x", ScopeType.Vm, "7", null)), Is.EqualTo("7"));
        });
    }

    [Test]
    public void SpaceLabel_WhenUnknownSpace_ShouldReturnItAsIs()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.SpaceLabel(Spaces.Labo), Is.EqualTo("Labo"));
            Assert.That(RightsLabelRules.SpaceLabel("autre"), Is.EqualTo("autre"));
        });
    }

    [Test]
    public void SpacesOf_WhenSomeSpaces_ShouldFlagSeenOnes()
    {
        var access = new EffectiveAccessDto { PrincipalId = "u", Spaces = [Spaces.Labo], Grants = [new AccessGrant(Capabilities.Pilotage, ScopeType.All, null, null)] };
        var on = RightsLabelRules.SpacesOf(access).ToDictionary(s => s.Label, s => s.On);
        Assert.That(on, Is.EqualTo(new Dictionary<string, bool> { ["Infrastructure"] = false, ["Labo"] = true, ["Clients"] = false, ["Pilotage"] = true }));
    }

    [Test]
    public void PasswordLabel_WhenEachState_ShouldGiveItsText()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.PasswordLabel(new UserDto { Id = "1", Login = "a", DisplayName = "A", HasPassword = false }), Is.EqualTo("sans mot de passe"));
            Assert.That(RightsLabelRules.PasswordLabel(new UserDto { Id = "1", Login = "a", DisplayName = "A", HasPassword = true, MustChangePassword = true }), Is.EqualTo("mot de passe provisoire"));
            Assert.That(RightsLabelRules.PasswordLabel(new UserDto { Id = "1", Login = "a", DisplayName = "A", HasPassword = true }), Is.EqualTo("mot de passe jamais changé par la personne"));
        });
    }

    [Test]
    public void RevocationWho_WhenRoleRevoke_ShouldBeEmpty()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.RevocationWho(new AdminRevocationDto { Gesture = AdminGesture.RoleRevoke, LoserNames = "Anne" }), Is.Empty);
            Assert.That(RightsLabelRules.RevocationWho(new AdminRevocationDto { Gesture = AdminGesture.PasswordReset }), Is.EqualTo("Mot de passe remis à qui confirme · "));
            Assert.That(RightsLabelRules.RevocationWho(new AdminRevocationDto { Gesture = AdminGesture.UserDelete, LoserNames = "Anne" }), Is.EqualTo("Perd l'admin : Anne · "));
            Assert.That(RightsLabelRules.RevocationWho(new AdminRevocationDto { Gesture = AdminGesture.UserDelete, LoserNames = "", GainerNames = "Bob" }), Is.EqualTo("Reçoit l'admin : Bob · "));
        });
    }

    [Test]
    public void RevocationOutcome_WhenCancelledOrRefusedOrConfirmed_ShouldSayWhatHappened()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.RevocationOutcome(new AdminRevocationDto { Status = AdminRevocationStatus.Cancelled, DecidedByName = "Bob" }), Is.EqualTo("Demande annulée par Bob, rien n'a changé"));
            Assert.That(RightsLabelRules.RevocationOutcome(new AdminRevocationDto { Status = AdminRevocationStatus.Refused, DecidedByName = "Bob" }), Is.EqualTo("Demande annulée : refusée par Bob, rien n'a changé"));
            Assert.That(RightsLabelRules.RevocationOutcome(new AdminRevocationDto { Status = AdminRevocationStatus.Confirmed, Gesture = AdminGesture.PasswordReset, Summary = "S", DecidedByName = "Bob" }), Is.EqualTo("S : confirmé par Bob"));
            Assert.That(RightsLabelRules.RevocationOutcome(new AdminRevocationDto { Status = AdminRevocationStatus.Expired, Gesture = AdminGesture.RoleRevoke, RoleName = "R", PrincipalName = "P" }), Is.EqualTo("Demande expirée : P garde R"));
        });
    }

    [Test]
    public void ScopesFor_WhenLockedOrUnknownRole_ShouldGiveTheirScopes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.ScopesFor(Profiles.AdminInfra, []), Is.EqualTo(new[] { ScopeType.All, ScopeType.Datacenter }));
            Assert.That(RightsLabelRules.ScopesFor(Profiles.Bloque, []), Is.EqualTo(new[] { ScopeType.All }));
            Assert.That(RightsLabelRules.ScopesFor("inconnu", []), Is.EqualTo(new[] { ScopeType.All }));
        });
    }

    [Test]
    public void IsBlocked_WhenDirectOrByGroup_ShouldBeTrue()
    {
        IReadOnlyList<AssignmentDto> list = [Assign(PrincipalType.Group, "g1", Profiles.Bloque), Assign(PrincipalType.User, "u2", Profiles.AdminInfra)];
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.IsBlocked("u1", ["g1"], list), Is.True);
            Assert.That(RightsLabelRules.IsBlocked("u1", [], list), Is.False);
            Assert.That(RightsLabelRules.IsBlocked("u2", [], list), Is.False);
        });
    }

    [Test]
    public void HasRights_WhenRoleOnPersonOrLinkedGroup_ShouldBeTrue()
    {
        IReadOnlyList<AssignmentDto> list = [Assign(PrincipalType.User, "p1", Profiles.AdminInfra), Assign(PrincipalType.Group, "g9", Profiles.AdminInfra)];
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.HasRights(Person("p1"), list), Is.True);
            Assert.That(RightsLabelRules.HasRights(Person("p2", "g9"), list), Is.True);
            Assert.That(RightsLabelRules.HasRights(Person("p3", "g8"), list), Is.False);
        });
    }

    [Test]
    public void RoleNames_WhenDirectOrByGroup_ShouldListEveryRoleIncludingBlocked()
    {
        IReadOnlyList<AssignmentDto> list =
        [
            Assign(PrincipalType.User, "u", "Labo"), Assign(PrincipalType.Group, "g1", "Dev"), Assign(PrincipalType.User, "w", Profiles.Bloque)
        ];
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.RoleNames(list, PrincipalType.User, "u", ["g1"], p => p), Is.EqualTo(new[] { "Labo", "Dev" }));
            Assert.That(RightsLabelRules.RoleNames(list, PrincipalType.User, "w", [], p => p), Is.EqualTo(new[] { Profiles.Bloque }));
            Assert.That(RightsLabelRules.RoleNames(list, PrincipalType.User, "x", [], p => p), Is.Empty);
        });
    }

    [Test]
    public void RolesSummary_WhenZeroTwoOrThreeRoles_ShouldSummarize()
    {
        IReadOnlyList<AssignmentDto> list =
        [
            Assign(PrincipalType.User, "u", "A"), Assign(PrincipalType.User, "u", "B"), Assign(PrincipalType.User, "u", "C"),
            Assign(PrincipalType.User, "v", "A"), Assign(PrincipalType.User, "v", "B"), Assign(PrincipalType.User, "w", Profiles.Bloque)
        ];
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.RolesSummary(list, PrincipalType.User, "x", [], p => p), Is.EqualTo("aucun rôle"));
            Assert.That(RightsLabelRules.RolesSummary(list, PrincipalType.User, "v", [], p => p), Is.EqualTo("A · B"));
            Assert.That(RightsLabelRules.RolesSummary(list, PrincipalType.User, "u", [], p => p), Is.EqualTo("A · +2"));
            Assert.That(RightsLabelRules.RolesSummary(list, PrincipalType.User, "w", [], p => p), Is.EqualTo("aucun rôle"));
        });
    }

    [Test]
    public void CapabilityRank_WhenUnknown_ShouldSortLast()
    {
        Assert.That(RightsLabelRules.CapabilityRank("inconnue"), Is.EqualTo(int.MaxValue));
    }

    [Test]
    public void UsualScopes_WhenMostFunctionsShareTheirScopes_ShouldSayThemOncePerGroup()
    {
        var group = global::Entities.Services.FunctionCatalog.All.Where(f => f.Group == global::Entities.Models.FunctionGroup.Infrastructure).ToList();
        var usual = RightsLabelRules.UsualScopes(group);
        Assert.That(usual, Is.Not.Empty);
        Assert.That(group.Count(f => RightsLabelRules.ScopesText(f) == usual), Is.GreaterThanOrEqualTo(group.Count(f => RightsLabelRules.ScopesText(f) != usual)));
        Assert.That(RightsLabelRules.UsualScopes([]), Is.Empty);
        // In the middle of the sentence "On: …", each scope starts with a lowercase letter.
        Assert.That(usual.Split(", ").All(s => s.Length > 0 && !char.IsUpper(s[0])), Is.True, usual);
    }

    [Test]
    public void CopyRoles_WhenSourceHasDirectAndGroupRoles_ShouldCopyOnlyItsDirectRolesToTheNewPerson()
    {
        IReadOnlyList<AssignmentDto> assignments =
        [
            new() { Id = 1, PrincipalType = PrincipalType.User, PrincipalId = "u1", Profile = "operateur", ScopeType = ScopeType.Datacenter, ScopeId = "dc1", ScopeLabel = "Paris" },
            new() { Id = 2, PrincipalType = PrincipalType.User, PrincipalId = "u1", Profile = "lecteur" },
            new() { Id = 3, PrincipalType = PrincipalType.Group, PrincipalId = "u1", Profile = "admin" },
            new() { Id = 4, PrincipalType = PrincipalType.User, PrincipalId = "u2", Profile = "admin" }
        ];

        var copies = RightsLabelRules.CopyRoles(assignments, "u1", "new");

        Assert.Multiple(() =>
        {
            Assert.That(copies.Select(c => c.Profile), Is.EqualTo(new[] { "operateur", "lecteur" }));
            Assert.That(copies.All(c => c is { PrincipalType: PrincipalType.User, PrincipalId: "new" }), Is.True);
            Assert.That(copies[0], Is.EqualTo(new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = "new", Profile = "operateur", ScopeType = ScopeType.Datacenter, ScopeId = "dc1", ScopeLabel = "Paris"
            }));
        });
    }
}
