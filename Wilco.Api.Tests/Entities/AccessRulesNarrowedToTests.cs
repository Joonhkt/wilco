using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>API/MCP key narrowed to object groups: invariants of the core.</summary>
[TestFixture]
public sealed class AccessRulesNarrowedToTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _Roles = FunctionCatalog.DefaultRoleFunctions;

    private static ObjectGroupMemberDto M(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static ObjectGroupDto G(string id, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = id, Members = members };

    private static readonly Dictionary<string, ObjectGroupDto> _Groups = new[]
    {
        G("dev", M(ObjectMemberType.Pool, "dc1/dev"), M(ObjectMemberType.Storage, "dc1/ceph-dev")),
        G("prod", M(ObjectMemberType.Pool, "dc1/prod")),
        G("web", M(ObjectMemberType.Vm, "dc1/300")),
        G("parent", M(ObjectMemberType.Group, "dev"), M(ObjectMemberType.Group, "web")),
        G("lyon", M(ObjectMemberType.Datacenter, "dc2")),
        G(ObjectGroupRules.BuiltInId("dc1"), M(ObjectMemberType.Datacenter, "dc1"))
    }.ToDictionary(g => g.Id, StringComparer.Ordinal);

    private static AssignmentDto On(string profile, ScopeType scope, string? id) => new() { PrincipalId = "p", Profile = profile, ScopeType = scope, ScopeId = id };

    private static IReadOnlyList<AccessGrant> Person(params AssignmentDto[] assignments) => AccessRules.Grants(assignments, _Roles, _Groups);

    private static IEnumerable<(string, ScopeType, string?)> Keys(IEnumerable<AccessGrant> grants) =>
        grants.Select(g => (g.Capability, g.ScopeType, g.ScopeId)).OrderBy(k => k.Capability, StringComparer.Ordinal).ThenBy(k => k.ScopeType)
            .ThenBy(k => k.ScopeId, StringComparer.Ordinal);

    private static IReadOnlyList<AccessGrant> Narrow(IReadOnlyList<AccessGrant> grants, params string[] perimeter) =>
        AccessRules.NarrowedTo(grants, perimeter, _Groups);

    [Test]
    public void NarrowedTo_WhenPerimeterIsNull_ShouldReturnTheSameGrants()
    {
        var person = Person(On(Profiles.AdminInfra, ScopeType.All, null));

        Assert.That(Keys(AccessRules.NarrowedTo(person, null, _Groups)), Is.EqualTo(Keys(person)));
    }

    [Test]
    public void NarrowedTo_WhenKeyHasOneOfThePersonsGroups_ShouldKeepOnlyItsObjects()
    {
        var person = Person(On(Profiles.OperateurInfra, ScopeType.Group, "dev"), On(Profiles.OperateurInfra, ScopeType.Group, "prod"));
        var power = AccessScope.Of(Narrow(person, "dev"), Capabilities.VmPower);

        Assert.Multiple(() =>
        {
            Assert.That(power.CoversGuest("dc1", 101, "dev"), Is.True);
            Assert.That(power.CoversGuest("dc1", 102, "prod"), Is.False);
            Assert.That(AccessScope.Of(Narrow(person, "dev"), Capabilities.VmBackups).CoversStorage("dc1", "ceph-dev"), Is.True);
        });
    }

    [Test]
    public void NarrowedTo_WhenThePersonHasEverything_ShouldKeepOnlyTheKeyGroups()
    {
        var narrowed = Narrow(Person(On(Profiles.AdminInfra, ScopeType.All, null)), "dev");
        var power = AccessScope.Of(narrowed, Capabilities.VmPower);

        Assert.Multiple(() =>
        {
            Assert.That(power.CoversGuest("dc1", 101, "dev"), Is.True);
            Assert.That(power.CoversGuest("dc1", 102, "prod"), Is.False);
            Assert.That(power.CoversGuest("dc2", 103, null), Is.False);
            Assert.That(narrowed.Any(g => g.ScopeType == ScopeType.All), Is.False);
        });
    }

    [Test]
    public void NarrowedTo_WhenKeyHasAGroupThePersonLost_ShouldGrantNothingThere()
    {
        var person = Person(On(Profiles.OperateurInfra, ScopeType.Group, "prod"));

        Assert.That(Narrow(person, "dev"), Is.Empty);
    }

    [Test]
    public void NarrowedTo_WhenTheGroupIsUnknown_ShouldGrantNothing()
    {
        var person = Person(On(Profiles.AdminInfra, ScopeType.All, null));

        Assert.Multiple(() =>
        {
            Assert.That(Narrow(person, "gone"), Is.Empty);
            Assert.That(AccessRules.NarrowedTo(person, ["dev"], null), Is.Empty);
        });
    }

    [Test]
    public void NarrowedTo_WhenFunctionIsPbsAuditOrClients_ShouldDropIt()
    {
        var narrowed = Narrow(Person(On(Profiles.AdminInfra, ScopeType.All, null)), ObjectGroupRules.BuiltInId("dc1"));
        var functions = narrowed.Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(functions, Does.Contain(Capabilities.VmPower));
            Assert.That(functions, Does.Not.Contain(Capabilities.Datacenters), "fonction de « Tout » seulement");
            Assert.That(functions.Intersect(AccessRules.ClosedToNarrowedKey), Is.Empty);
            Assert.That(narrowed.Any(g => g.ScopeType is ScopeType.Client or ScopeType.PbsServer or ScopeType.Datastore or ScopeType.All), Is.False);
        });
    }

    [Test]
    public void NarrowedTo_WhenAnyInput_ShouldNeverGrantMoreThanThePerson()
    {
        AssignmentDto[][] people =
        [
            [On(Profiles.AdminInfra, ScopeType.All, null)],
            [On(Profiles.OperateurInfra, ScopeType.Datacenter, "dc1")],
            [On(Profiles.OperateurInfra, ScopeType.Pool, "dc1/dev"), On(Profiles.LectureInfra, ScopeType.All, null)],
            [On(Profiles.OperateurInfra, ScopeType.Vm, "dc1/300")],
            [On(Profiles.OperateurInfra, ScopeType.Group, "web"), On(Profiles.SupportClient, ScopeType.All, null)],
            [On(Profiles.LectureInfra, ScopeType.Group, "lyon")]
        ];
        string[][] perimeters = [["dev"], ["prod"], ["web"], ["parent"], ["lyon"], [ObjectGroupRules.BuiltInId("dc1")], ["dev", "lyon"], ["gone"]];
        var beyond = new List<string>();
        foreach (var assignments in people)
        {
            var person = Person(assignments);
            foreach (var perimeter in perimeters)
                beyond.AddRange(Narrow(person, perimeter)
                    .Where(g => !AccessRules.Allows(person, g.Capability, g.ScopeType, g.ScopeId, AccessRules.DatacenterOf(g.ScopeType, g.ScopeId)))
                    .Select(g => $"{assignments[0].Profile}/{string.Join('+', perimeter)}: {g.Capability} {g.ScopeType} {g.ScopeId}"));
        }

        Assert.That(beyond, Is.Empty);
    }

    [Test]
    public void NarrowedTo_WhenAppliedTwice_ShouldReturnTheSameGrants()
    {
        var person = Person(On(Profiles.OperateurInfra, ScopeType.Datacenter, "dc1"), On(Profiles.LectureInfra, ScopeType.Group, "lyon"));
        var once = Narrow(person, "parent", "lyon");

        Assert.That(Keys(Narrow(once, "parent", "lyon")), Is.EqualTo(Keys(once)));
    }

    [Test]
    public void NarrowedTo_WhenKeyHasAParentGroup_ShouldIncludeItsSubgroups()
    {
        var power = AccessScope.Of(Narrow(Person(On(Profiles.OperateurInfra, ScopeType.Datacenter, "dc1")), "parent"), Capabilities.VmPower);

        Assert.Multiple(() =>
        {
            Assert.That(power.CoversGuest("dc1", 101, "dev"), Is.True);
            Assert.That(power.CoversGuest("dc1", 300, null), Is.True);
            Assert.That(power.CoversGuest("dc1", 102, "prod"), Is.False);
        });
    }

    [Test]
    public void NarrowedTo_WhenThePersonHasOnlyAVmOfTheKeyGroup_ShouldKeepThatVmOnly()
    {
        var power = AccessScope.Of(Narrow(Person(On(Profiles.OperateurInfra, ScopeType.Vm, "dc1/300")), "lyon", ObjectGroupRules.BuiltInId("dc1")),
            Capabilities.VmPower);

        Assert.Multiple(() =>
        {
            Assert.That(power.CoversGuest("dc1", 300, null), Is.True);
            Assert.That(power.CoversGuest("dc1", 301, null), Is.False);
        });
    }

    [Test]
    public void ForKey_WhenFunctionsAndGroupsAreGiven_ShouldApplyBoth()
    {
        var access = new EffectiveAccessDto { PrincipalId = "p", Grants = Person(On(Profiles.AdminInfra, ScopeType.All, null)) };
        var key = AccessRules.ForKey(access, new HashSet<string>(StringComparer.Ordinal) { Capabilities.Infrastructure, Capabilities.AuditRead }, ["dev"], _Groups);

        Assert.Multiple(() =>
        {
            Assert.That(key.Grants.Select(g => g.Capability).Distinct(), Is.EquivalentTo(new[] { Capabilities.Infrastructure }));
            Assert.That(AccessScope.Of(key.Grants, Capabilities.Infrastructure).CoversGuest("dc1", 102, "prod"), Is.False);
            Assert.That(key.Roles, Does.Not.Contain(UserRoles.DevOps));
            Assert.That(AccessRules.ForKey(access, null, null, null), Is.SameAs(access));
        });
    }

    [Test]
    public void PerimeterOf_WhenStoredTextIsBlankOrRepeated_ShouldNormalize()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AccessRules.PerimeterOf(null), Is.Null);
            Assert.That(AccessRules.PerimeterOf(" , "), Is.Null);
            Assert.That(AccessRules.PerimeterOf("dev, web,dev"), Is.EqualTo(new[] { "dev", "web" }));
            Assert.That(AccessRules.PerimeterText(["web", "dev", "web"]), Is.EqualTo("dev,web"));
            Assert.That(AccessRules.PerimeterText([]), Is.Null);
        });
    }
}
