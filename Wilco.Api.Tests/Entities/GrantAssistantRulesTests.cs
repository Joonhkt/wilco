using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Give rights" wizard: who, roles, VM pool and what it needs, summary.</summary>
[TestFixture]
public sealed class GrantAssistantRulesTests
{
    private static ObjectGroupMemberDto Member(ObjectMemberType type, string id, string? label = null) => new() { Type = type, Id = id, Label = label ?? id };

    private static SuggestionsDto Suggestions() => new("lyon", "dev", 7, "dev",
    [
        new SuggestedObject(ObjectMemberType.Pool, "lyon/dev", "dev", true, SuggestReason.Pool, 7),
        new SuggestedObject(ObjectMemberType.Storage, "lyon/dev", "dev", true, SuggestReason.SameName, 0),
        new SuggestedObject(ObjectMemberType.Network, "lyon/localnetwork/dev-lan", "dev-lan", false, SuggestReason.UsedByVms, 5),
        new SuggestedObject(ObjectMemberType.Iso, "lyon/cephfs:iso/debian-13.iso", "debian-13.iso", false, SuggestReason.UsedByVms, 2)
    ]);

    [Test]
    public void Who_WhenUsersPeopleAndGroupsAreGiven_ShouldListLocalAccountsThenPeopleThenGroupsWithTheirHint()
    {
        var users = new[] { new UserDto { Id = "u1", Login = "zoe", DisplayName = "Zoé Imbert" } };
        var people = new[]
        {
            new ExternalPersonDto { Id = "u1", DisplayName = "Doublon" },
            new ExternalPersonDto { Id = "o9", DisplayName = "Léa Roy", Login = "lea@example.com", SourceLabel = "Entra ID" }
        };
        var groups = new[] { new GroupDto { Id = "g1", Name = "Équipe Dev", MemberIds = ["u1", "u2"], PeopleCount = 4 } };

        var who = GrantAssistantRules.Who(users, people, groups);

        Assert.That(who.Select(w => w.Key), Is.EqualTo(new[] { "u:u1", "u:o9", "g:g1" }));
        Assert.That(who.Take(2).Select(w => w.Name), Is.EqualTo(new[] { "Zoé Imbert (zoe)", "Léa Roy (lea@example.com)" }), "two people may choose the same name");
        Assert.That(who[1].Hint, Is.EqualTo("Entra ID"));
        Assert.That(who[2].Type, Is.EqualTo(PrincipalType.Group));
        Assert.That(who[2].Hint, Does.Contain("6"));
    }

    [Test]
    public void GrantableRoles_WhenBlockedAndOpenRolesAreGiven_ShouldKeepOnlyRolesGivenOnGroups()
    {
        var roles = new[]
        {
            new RoleDto { Id = Profiles.OperateurInfra, Name = "Opérateur infra", Functions = [Capabilities.Infrastructure, Capabilities.VmPower] },
            new RoleDto { Id = Profiles.Bloque, Name = "Bloqué" }
        };

        var grantable = GrantAssistantRules.GrantableRoles(roles);

        Assert.That(grantable.Select(r => r.Id), Is.EqualTo(new[] { Profiles.OperateurInfra }));
    }

    // Infra admin taken from the quick line and given without seeing it; an administration role is never ticked by default.
    [Test]
    public void StartRole_WhenTheQuickLineRoleIsAnAdminRole_ShouldStartWithNoRole()
    {
        var roles = new[]
        {
            new RoleDto { Id = Profiles.OperateurInfra, Name = "Opérateur infra", Functions = [Capabilities.VmPower] },
            new RoleDto { Id = Profiles.AdminInfra, Name = "Admin infra" },
            new RoleDto { Id = "droits", Name = "Gestion des droits", Functions = [Capabilities.RightsManage] }
        };

        Assert.Multiple(() =>
        {
            Assert.That(GrantAssistantRules.StartRole(Profiles.OperateurInfra, roles), Is.EqualTo(Profiles.OperateurInfra));
            Assert.That(GrantAssistantRules.StartRole(Profiles.AdminInfra, roles), Is.Empty);
            Assert.That(GrantAssistantRules.StartRole("droits", roles), Is.Empty);
            Assert.That(GrantAssistantRules.StartRole("inconnu", roles), Is.Empty);
        });
    }

    [Test]
    public void StartRole_WhenTheCallerCannotGiveTheRole_ShouldStartWithNoRole()
    {
        var roles = new[] { new RoleDto { Id = Profiles.OperateurInfra, Name = "Opérateur infra", Functions = [Capabilities.VmPower] } };
        AccessGrant[] rightsOnly = [new(Capabilities.RightsManage, ScopeType.All, null, null)];
        AccessGrant[] holder = [new(Capabilities.RightsManage, ScopeType.All, null, null), .. FunctionCatalog.Expand([Capabilities.VmPower]).Select(f => new AccessGrant(f, ScopeType.All, null, null))];

        Assert.Multiple(() =>
        {
            Assert.That(GrantAssistantRules.StartRole(Profiles.OperateurInfra, roles, rightsOnly), Is.Empty, "radio grisée : pas cochée");
            Assert.That(GrantAssistantRules.StartRole(Profiles.OperateurInfra, roles, holder), Is.EqualTo(Profiles.OperateurInfra));
        });
    }

    [TestCase("lyon/dev", "lyon", "dev")]
    [TestCase("lyon/dev/test", "lyon", "dev/test")]
    public void SplitPool_WhenTheIdHasADatacenterAndAPool_ShouldSplitOnTheFirstSlash(string id, string datacenter, string pool)
    {
        Assert.That(GrantAssistantRules.SplitPool(id), Is.EqualTo((datacenter, pool)));
    }

    [TestCase("")]
    [TestCase("dev")]
    [TestCase("/dev")]
    [TestCase("lyon/")]
    public void SplitPool_WhenTheIdIsNotDatacenterSlashPool_ShouldGiveNothing(string id)
    {
        Assert.That(GrantAssistantRules.SplitPool(id), Is.Null);
    }

    [Test]
    public void CheckedByDefault_WhenSuggestionsAreRead_ShouldTickThePoolAndWhatBearsItsName()
    {
        Assert.That(GrantAssistantRules.CheckedByDefault(Suggestions()), Is.EquivalentTo(new[] { "lyon/dev" }));
    }

    [Test]
    public void ItemHint_WhenTheReasonsDiffer_ShouldSaySameNameOrWhoUsesIt()
    {
        var items = Suggestions().Items;

        Assert.That(GrantAssistantRules.ItemHint(items[1]), Is.EqualTo("même nom"));
        Assert.That(GrantAssistantRules.ItemHint(items[2]), Does.Contain("5 VM"));
        Assert.That(GrantAssistantRules.ItemHint(items[3]), Does.Contain("2 VM").And.Contain("montée"));
    }

    [Test]
    public void PoolGroupMembers_WhenSomeBoxesAreUnticked_ShouldKeepThePoolAndTheTickedObjectsOnly()
    {
        var members = GrantAssistantRules.PoolGroupMembers(Suggestions(), new HashSet<string> { "lyon/localnetwork/dev-lan" });

        Assert.That(members.Select(m => m.Type), Is.EqualTo(new[] { ObjectMemberType.Pool, ObjectMemberType.Network }));
        // The datacenter name follows each kept object, as for those chosen in the selector.
        Assert.That(GrantAssistantRules.PoolGroupMembers(Suggestions() with { DatacenterName = "Lyon" }, new HashSet<string>()).Single().Label, Is.EqualTo("dev (Lyon)"));
    }

    [Test]
    public void PoolGroupError_WhenTheNameIsEmptyOrTaken_ShouldSayWhy()
    {
        var existing = new[] { new ObjectGroupDto { Id = "g1", Name = "Dev" } };

        Assert.That(GrantAssistantRules.PoolGroupError("  ", existing), Is.Not.Null);
        Assert.That(GrantAssistantRules.PoolGroupError("dev", existing), Does.Contain("dev").And.Contain("existe déjà"));
        Assert.That(GrantAssistantRules.PoolGroupError("dev-2", existing), Is.Null);
    }

    [TestCase(AssistantWhere.Groups, 0, false, false)]
    [TestCase(AssistantWhere.Groups, 1, false, true)]
    [TestCase(AssistantWhere.Pool, 0, false, false)]
    [TestCase(AssistantWhere.Pool, 0, true, true)]
    public void CanGive_WhenWhoAndRoleAreChosen_ShouldNeedGroupsOrALoadedPool(AssistantWhere where, int groups, bool pool, bool expected)
    {
        Assert.That(GrantAssistantRules.CanGive("u:u1", Profiles.OperateurInfra, where, groups, pool), Is.EqualTo(expected));
        Assert.That(GrantAssistantRules.CanGive("", Profiles.OperateurInfra, where, groups, pool), Is.False);
        Assert.That(GrantAssistantRules.CanGive("u:u1", "", where, groups, pool), Is.False);
    }

    [Test]
    public void NotSeen_WhenTheGroupHoldsAPoolStorageAndNetwork_ShouldNameNodesOtherVmsAndPbs()
    {
        var notSeen = GrantAssistantRules.NotSeen([Member(ObjectMemberType.Pool, "lyon/dev"), Member(ObjectMemberType.Storage, "lyon/dev")]);

        Assert.That(notSeen, Is.EqualTo(new[] { "les nœuds", "les autres VM", "PBS" }));
    }

    [Test]
    public void NotSeen_WhenTheGroupHoldsNodesAndPbs_ShouldNotClaimTheyStayClosed()
    {
        var notSeen = GrantAssistantRules.NotSeen([Member(ObjectMemberType.Node, "lyon/pve1"), Member(ObjectMemberType.PbsServer, "pbs1")]);

        Assert.That(notSeen, Is.EqualTo(new[] { "les VM" }));
    }

    [Test]
    public void NotSeen_WhenAWholeDatacenterIsGiven_ShouldSayNothingIsClosed()
    {
        Assert.That(GrantAssistantRules.NotSeen([Member(ObjectMemberType.Datacenter, "paris")]), Is.Empty);
        Assert.That(GrantAssistantRules.NotSeenSentence("Zoé", []), Is.Empty);
    }

    [Test]
    public void NotSeen_WhenAClientIsGiven_ShouldSayNothingIsClosed() =>
        Assert.That(GrantAssistantRules.NotSeen([Member(ObjectMemberType.Client, "ACME")]), Is.Empty);

    [Test]
    public void HeldMembers_WhenThePersonAlreadyHoldsANodeOrAll_ShouldNotSayTheyStayClosed()
    {
        var groups = new Dictionary<string, ObjectGroupDto>(StringComparer.Ordinal)
        {
            ["g1"] = new() { Id = "g1", Name = "nœud", Members = [Member(ObjectMemberType.Node, "lyon/pve1")] }
        };
        AssignmentDto[] node = [new() { PrincipalType = PrincipalType.User, PrincipalId = "u1", Profile = "r", ScopeType = ScopeType.Group, ScopeId = "g1" }];
        AssignmentDto[] all = [new() { PrincipalType = PrincipalType.User, PrincipalId = "u1", Profile = "r", ScopeType = ScopeType.All }];
        ObjectGroupMemberDto[] given = [Member(ObjectMemberType.Vm, "lyon/101")];

        Assert.Multiple(() =>
        {
            Assert.That(GrantAssistantRules.NotSeen([.. given, .. GrantAssistantRules.HeldMembers(PrincipalType.User, "u1", node, groups)]),
                Is.EqualTo(new[] { "les autres VM", "PBS" }));
            Assert.That(GrantAssistantRules.NotSeen([.. given, .. GrantAssistantRules.HeldMembers(PrincipalType.User, "u1", all, groups)]), Is.Empty);
            Assert.That(GrantAssistantRules.NotSeen([.. given, .. GrantAssistantRules.HeldMembers(PrincipalType.User, "u2", all, groups)]),
                Is.EqualTo(new[] { "les nœuds", "les autres VM", "PBS" }));
        });
    }

    [Test]
    public void NotSeenSentence_WhenThreeThingsStayClosed_ShouldListThemWithNi()
    {
        Assert.That(GrantAssistantRules.NotSeenSentence("Zoé Imbert", ["les nœuds", "les autres VM", "PBS"]), Is.EqualTo("Zoé Imbert ne verra ni les nœuds, ni les autres VM, ni PBS."));
    }

    [Test]
    public void Summary_WhenAPoolGroupIsCreated_ShouldNameTheRoleTheGroupAndItsObjects()
    {
        var members = GrantAssistantRules.PoolGroupMembers(Suggestions(), GrantAssistantRules.CheckedByDefault(Suggestions()));

        var summary = GrantAssistantRules.Summary("Zoé Imbert", "Opérateur infra", ["dev"], members);

        Assert.That(summary, Is.EqualTo("Zoé Imbert aura le rôle Opérateur infra sur le groupe d'objets dev : le pool dev et le stockage dev."));
    }

    [Test]
    public void Summary_WhenSeveralExistingGroupsAreGiven_ShouldListThemWithoutObjects()
    {
        Assert.That(GrantAssistantRules.Summary("Équipe Dev", "Lecture infra", ["dev", "web-acme"], null),
            Is.EqualTo("Équipe Dev aura le rôle Lecture infra sur les groupes d'objets dev et web-acme."));
    }
}
