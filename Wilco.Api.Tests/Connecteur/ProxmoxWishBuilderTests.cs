using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>What Wilco wants on a datacenter: the strongest profile among the applicable rights, Blocked first, nothing without a right here.</summary>
[TestFixture]
public sealed class ProxmoxWishBuilderTests
{
    private static AssignmentDto Group(string groupId, string profile, ScopeType scope = ScopeType.All, string? scopeId = null) =>
        new() { PrincipalType = PrincipalType.Group, PrincipalId = groupId, Profile = profile, ScopeType = scope, ScopeId = scopeId };

    private static ProxmoxPerson Person(params string[] groups) => new(ProxmoxPersonKind.Entra, "oid-1", "jules@example.net", true, groups, "oid-1");

    private static string? ProfileOf(ProxmoxPerson person, string datacenter, params AssignmentDto[] assignments) =>
        ProxmoxWishBuilder.Build([person], assignments, datacenter).Single().Profile;

    /// <summary>The rights of a local account are saved under its bare identifier: Blocked takes its Proxmox and PBS accounts away as through a group.</summary>
    [Test]
    public void Build_WhenALocalAccountIsBlockedItself_ShouldTakeItsRightsAway()
    {
        var person = new ProxmoxPerson(ProxmoxPersonKind.Local, "7", "bob", true, ["g1"], "user:7");
        AssignmentDto Own(string id, string profile) => new() { PrincipalType = PrincipalType.User, PrincipalId = id, Profile = profile, ScopeType = ScopeType.All };
        string? OnPbs(params AssignmentDto[] rights) => PbsWishBuilder.Build([person], rights, AccessRules.Grants, "s1", []).Single(w => w.ExternalId == "7").Profile;
        var admin = Group("g1", Profiles.AdminInfra);

        Assert.Multiple(() =>
        {
            Assert.That(ProfileOf(person, "dc1", admin, Own("7", Profiles.Bloque)), Is.EqualTo(Profiles.Bloque));
            Assert.That(ProfileOf(person, "dc1", admin, Own("17", Profiles.Bloque)), Is.EqualTo(Profiles.AdminInfra), "somebody else");
            Assert.That(OnPbs(admin), Is.Not.Null);
            Assert.That(OnPbs(admin, Own("7", Profiles.Bloque)), Is.Null);
            Assert.That(ProfileOf(person with { GroupIds = [] }, "dc1", Own("7", Profiles.AdminInfra)), Is.Null, "a group gives the Proxmox account");
        });
    }

    [Test]
    public void Build_WhenGroupHasAllScope_ShouldWishItsProfileOnEveryDatacenter() =>
        Assert.That(ProfileOf(Person("g1"), "dc1", Group("g1", Profiles.OperateurInfra)), Is.EqualTo(Profiles.OperateurInfra));

    /// <summary>Carry-over of rights into object groups: Proxmox identities keep exactly their profiles (default group = the old datacenter).</summary>
    [Test]
    public void Build_WhenRightsWereMigratedToObjectGroups_ShouldWishTheSameProfiles()
    {
        var builtIn = global::Entities.Services.ObjectGroupRules.BuiltInId("dc1");
        var groups = new Dictionary<string, ObjectGroupDto>
        {
            [builtIn] = global::Entities.Services.ObjectGroupRules.ForDatacenter(builtIn, "dc1", "Datacenter Paris"),
            ["pool"] = new()
            {
                Id = "pool", Name = "Pool Paris/web",
                Members = [new() { Type = ObjectMemberType.Pool, Id = "dc1/web" }]
            }
        };
        AssignmentDto[] before = [Group("g1", Profiles.LectureInfra, ScopeType.Datacenter, "dc1"), Group("g2", Profiles.OperateurInfra, ScopeType.Pool, "dc1/web")];
        AssignmentDto[] after = [Group("g1", Profiles.LectureInfra, ScopeType.Group, builtIn), Group("g2", Profiles.OperateurInfra, ScopeType.Group, "pool")];

        string? Wish(AssignmentDto[] rights, string dc, params string[] memberOf) =>
            ProxmoxWishBuilder.Build([Person(memberOf)], ProxmoxWishBuilder.Legacy(rights, groups), dc).Single().Profile;

        Assert.Multiple(() =>
        {
            Assert.That(Wish(after, "dc1", "g1"), Is.EqualTo(Wish(before, "dc1", "g1")).And.EqualTo(Profiles.LectureInfra));
            Assert.That(Wish(after, "dc2", "g1"), Is.Null);
            Assert.That(Wish(after, "dc1", "g2"), Is.EqualTo(Wish(before, "dc1", "g2")).And.Null, "un pool reste dans wilco");
            Assert.That(Wish(after, "dc1", "g1", "g2"), Is.EqualTo(Profiles.LectureInfra));
        });
    }

    [Test]
    public void Build_WhenRightIsOnAnotherDatacenter_ShouldWishNothingHere()
    {
        var right = Group("g1", Profiles.OperateurInfra, ScopeType.Datacenter, "dc2");
        Assert.Multiple(() =>
        {
            Assert.That(ProfileOf(Person("g1"), "dc1", right), Is.Null);
            Assert.That(ProfileOf(Person("g1"), "dc2", right), Is.EqualTo(Profiles.OperateurInfra));
        });
    }

    // Least privilege on the Proxmox side: a fine-grained scope never gives the profile group (ACL on /), even on this datacenter.
    [TestCase(ScopeType.Pool, "dc1/acme")]
    [TestCase(ScopeType.Vm, "dc1/104")]
    [TestCase(ScopeType.Client, "acme")]
    [TestCase(ScopeType.Labo, null)]
    [TestCase(ScopeType.Group, "inconnu")]
    public void Build_WhenScopeIsFinerThanTheWholeDatacenter_ShouldNotGiveTheProfileGroup(ScopeType scope, string? scopeId) =>
        Assert.That(ProfileOf(Person("g1"), "dc1", Group("g1", Profiles.OperateurInfra, scope, scopeId)), Is.Null);

    private static ObjectGroupDto ObjectGroup(string id, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = id, Members = members };

    private static ObjectGroupMemberDto Member(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static string? ProfileByGroup(string datacenter, string groupId, params ObjectGroupDto[] groups) =>
        ProxmoxWishBuilder.Build([Person("g1")], [Group("g1", Profiles.OperateurInfra, ScopeType.Group, groupId)], datacenter,
            new ProxmoxReach(groups.ToDictionary(g => g.Id, StringComparer.Ordinal))).Single().Profile;

    // A datacenter is granted through its default group ("dc:dc1"): like the old "datacenter" scope, account on it alone.
    [Test]
    public void Build_WhenBuiltInDatacenterGroup_ShouldWishTheProfileOnThatDatacenterOnly() =>
        Assert.Multiple(() =>
        {
            Assert.That(ProfileByGroup("dc1", "dc:dc1"), Is.EqualTo(Profiles.OperateurInfra));
            Assert.That(ProfileByGroup("dc2", "dc:dc1"), Is.Null);
        });

    [Test]
    public void Build_WhenObjectGroupHoldsTheWholeDatacenterThroughAnInnerGroup_ShouldWishTheProfile()
    {
        var outer = ObjectGroup("lyon", Member(ObjectMemberType.Group, "dev"), Member(ObjectMemberType.Vm, "dc1/104"));
        var inner = ObjectGroup("dev", Member(ObjectMemberType.Datacenter, "dc2"));
        Assert.Multiple(() =>
        {
            Assert.That(ProfileByGroup("dc2", "lyon", outer, inner), Is.EqualTo(Profiles.OperateurInfra));
            Assert.That(ProfileByGroup("dc1", "lyon", outer, inner), Is.Null, "une VM de dc1 ne donne pas / sur dc1");
        });
    }

    [Test]
    public void Build_WhenObjectGroupsLoop_ShouldStillFinish()
    {
        var a = ObjectGroup("a", Member(ObjectMemberType.Group, "b"));
        var b = ObjectGroup("b", Member(ObjectMemberType.Group, "a"), Member(ObjectMemberType.Datacenter, "dc1"));
        Assert.That(ProfileByGroup("dc1", "a", a, b), Is.EqualTo(Profiles.OperateurInfra));
    }

    [TestCase(ObjectMemberType.Pool, "dc1/acme")]
    [TestCase(ObjectMemberType.Vm, "dc1/104")]
    [TestCase(ObjectMemberType.Storage, "dc1/ceph")]
    [TestCase(ObjectMemberType.Node, "dc1/n1")]
    public void Build_WhenObjectGroupHoldsOnlyObjectsOfTheDatacenter_ShouldNotGiveTheProfileGroup(ObjectMemberType type, string id) =>
        Assert.That(ProfileByGroup("dc1", "equipe", ObjectGroup("equipe", Member(type, id))), Is.Null);

    // Security: Blocked also wins when the other right is fine-grained.
    [Test]
    public void Build_WhenBlockedAndFineScoped_ShouldWishBlocked() =>
        Assert.That(ProfileOf(Person("g1", "g2"), "dc1", Group("g1", Profiles.SupportClient, ScopeType.Pool, "dc1/acme"), Group("g2", Profiles.Bloque)),
            Is.EqualTo(Profiles.Bloque));

    // What wilco allows does not change: a right on a pool stays limited to that pool.
    [Test]
    public void Build_WhenPoolScoped_ShouldNotWidenWhatWilcoAllows()
    {
        var right = Group("g1", Profiles.OperateurInfra, ScopeType.Pool, "dc1/acme");
        var scope = AccessScope.Of(AccessRules.Grants([right]), Capabilities.VmPower);
        Assert.Multiple(() =>
        {
            Assert.That(scope.CoversGuest("dc1", 104, "acme"), Is.True);
            Assert.That(scope.CoversGuest("dc1", 200, "autre"), Is.False);
            Assert.That(scope.CoversDatacenter("dc1"), Is.False);
        });
    }

    [Test]
    public void People_WhenListed_ShouldKeepThePrincipal() =>
        Assert.That(ProxmoxWishBuilder.People([Person("g1")], [Group("g1", Profiles.SupportClient)])["oid-1"],
            Is.EqualTo(new ProxmoxWishBuilder.PersonInfo("jules@example.net", "all", "oid-1")));

    [Test]
    public void Build_WhenPersonCumulatesProfiles_ShouldTakeTheStrongestOne() =>
        Assert.That(ProfileOf(Person("g1", "g2"), "dc1", Group("g1", Profiles.LectureInfra), Group("g2", Profiles.OperateurInfra), Group("g3", Profiles.AdminInfra)),
            Is.EqualTo(Profiles.OperateurInfra));

    [Test]
    public void Build_WhenBlockedAnywhereOfHerRights_ShouldWishBlockedWhateverElse() =>
        Assert.That(ProfileOf(Person("g1", "g2"), "dc1", Group("g1", Profiles.AdminInfra), Group("g2", Profiles.Bloque)), Is.EqualTo(Profiles.Bloque));

    [Test]
    public void Build_WhenRightIsGivenDirectly_ShouldCountLikeAGroupOne()
    {
        var direct = new AssignmentDto { PrincipalType = PrincipalType.User, PrincipalId = "oid-1", Profile = Profiles.SupportClient, ScopeType = ScopeType.All };
        Assert.That(ProfileOf(Person(), "dc1", direct), Is.EqualTo(Profiles.SupportClient));
    }

    [Test]
    public void Build_WhenAnotherPersonOwnsTheRight_ShouldNotLeakItToThisOne()
    {
        var other = new AssignmentDto { PrincipalType = PrincipalType.User, PrincipalId = "oid-2", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All };
        Assert.That(ProfileOf(Person(), "dc1", other, Group("autre", Profiles.AdminInfra)), Is.Null);
    }

    [Test]
    public void Build_WhenAccountIsDisabled_ShouldKeepItInactive()
    {
        var disabled = Person("g1") with { Active = false };
        var wish = ProxmoxWishBuilder.Build([disabled], [Group("g1", Profiles.AdminInfra)], "dc1").Single();
        Assert.That(wish.Active, Is.False);
    }
}
