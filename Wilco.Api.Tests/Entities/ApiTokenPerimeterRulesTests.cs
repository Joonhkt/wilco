using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure core of the object groups screen of an API/MCP key: groups offered, pills, what is sent.</summary>
[TestFixture]
public sealed class ApiTokenPerimeterRulesTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _Roles = FunctionCatalog.DefaultRoleFunctions;

    private static ObjectGroupMemberDto M(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static ObjectGroupDto G(string id, string name, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = name, Members = members };

    private static readonly Dictionary<string, ObjectGroupDto> _Groups = new[]
    {
        G("dev", "dev", M(ObjectMemberType.Pool, "dc1/dev"), M(ObjectMemberType.Storage, "dc1/ceph-dev")),
        G("web", "web-acme", M(ObjectMemberType.Vm, "dc1/300")),
        ObjectGroupRules.ForDatacenter(ObjectGroupRules.BuiltInId("dc1"), "dc1", "Datacenter Paris")
    }.ToDictionary(g => g.Id, StringComparer.Ordinal);

    private static AssignmentDto On(string profile, ScopeType scope, string? id) => new() { PrincipalId = "p", Profile = profile, ScopeType = scope, ScopeId = id };

    private static IReadOnlyList<AccessGrant> Person(params AssignmentDto[] assignments) => AccessRules.Grants(assignments, _Roles, _Groups);

    [Test]
    public void Choices_WhenThePersonHasEverything_ShouldProposeEveryGroupDatacentersFirst()
    {
        var choices = ApiTokenPerimeterRules.Choices(Person(On(Profiles.AdminInfra, ScopeType.All, null)), _Groups);

        Assert.That(choices.Select(c => c.Name), Is.EqualTo(new[] { "Datacenter Paris", "dev", "web-acme" }));
    }

    [Test]
    public void Choices_WhenThePersonHoldsOneGroup_ShouldNotProposeAGroupWhereTheKeyWouldHaveNothing()
    {
        var choices = ApiTokenPerimeterRules.Choices(Person(On(Profiles.OperateurInfra, ScopeType.Group, "dev")), _Groups);

        Assert.Multiple(() =>
        {
            Assert.That(choices.Select(c => c.Id), Does.Contain("dev"));
            Assert.That(choices.Select(c => c.Id), Does.Not.Contain("web"), "jamais un groupe où la personne n'a rien");
            Assert.That(choices.Select(c => c.Id), Does.Not.Contain(ObjectGroupRules.BuiltInId("dc1")), "pas le datacenter entier pour une part");
        });
    }

    [Test]
    public void Choices_WhenThePersonHasNothing_ShouldProposeNothing() =>
        Assert.That(ApiTokenPerimeterRules.Choices([], _Groups), Is.Empty);

    [Test]
    public void Choices_WhenAnAdministratorNarrowsAKeyOfOneGroup_ShouldNotProposeWiderGroups()
    {
        var person = Person(On(Profiles.AdminInfra, ScopeType.All, null));

        var choices = ApiTokenPerimeterRules.Choices(person, _Groups, ["dev"]);

        Assert.That(choices.Select(c => c.Id), Is.EqualTo(new[] { "dev" }), "ni le datacenter entier ni un autre groupe");
    }

    [Test]
    public void Choices_ShouldCountTheDirectObjectsOfEachGroup()
    {
        var choices = ApiTokenPerimeterRules.Choices(Person(On(Profiles.AdminInfra, ScopeType.All, null)), _Groups);

        Assert.That(choices.Single(c => c.Id == "dev").Objects, Is.EqualTo(2));
    }

    [Test]
    public void Describe_WhenThePersonLostAGroup_ShouldMarkItLostAndKeepTheOthers()
    {
        var person = Person(On(Profiles.OperateurInfra, ScopeType.Group, "dev"));

        var described = ApiTokenPerimeterRules.Describe(["dev", "web", "gone"], _Groups, person);

        Assert.That(described, Is.EqualTo(new[]
        {
            new ApiTokenPerimeterGroupDto("dev", "dev", false),
            new ApiTokenPerimeterGroupDto("web", "web-acme", true),
            new ApiTokenPerimeterGroupDto("gone", "gone", true)
        }));
    }

    [Test]
    public void Describe_WhenTheKeyHasNoGroup_ShouldBeEmpty() =>
        Assert.That(ApiTokenPerimeterRules.Describe(null, _Groups, []), Is.Empty);

    [Test]
    public void Request_WhenEverywhere_ShouldSendNoGroupWhateverIsTicked() =>
        Assert.That(ApiTokenPerimeterRules.Request(false, ["dev"]), Is.Empty);

    [Test]
    public void Request_WhenOnlyHere_ShouldSendTheTickedGroupsOnce() =>
        Assert.That(ApiTokenPerimeterRules.Request(true, ["dev", "web", "dev"]), Is.EqualTo(new[] { "dev", "web" }));

    [TestCase(false, 0, true)]
    [TestCase(false, 2, true)]
    [TestCase(true, 0, false)]
    [TestCase(true, 1, true)]
    public void CanSave_WhenOnlyHereHasNoGroup_ShouldStayGreyed(bool onlyHere, int ticked, bool expected) =>
        Assert.That(ApiTokenPerimeterRules.CanSave(onlyHere, [.. Enumerable.Range(0, ticked).Select(i => "g" + i)]), Is.EqualTo(expected));

    [Test]
    public void InitialTicks_WhenAGroupIsLost_ShouldNotTickIt()
    {
        var groups = new[] { new ApiTokenPerimeterGroupDto("dev", "dev", false), new ApiTokenPerimeterGroupDto("web", "web-acme", true) };
        var choices = new[] { new ApiTokenPerimeterChoiceDto("dev", "dev", 2, false) };

        Assert.That(ApiTokenPerimeterRules.InitialTicks(groups, choices), Is.EqualTo(new[] { "dev" }));
    }

    [Test]
    public void Chips_WhenMoreThanThreeGroups_ShouldShowThreeAndCountTheRestLostLast()
    {
        var groups = new[]
        {
            new ApiTokenPerimeterGroupDto("a", "a", true), new ApiTokenPerimeterGroupDto("b", "b", false), new ApiTokenPerimeterGroupDto("c", "c", false),
            new ApiTokenPerimeterGroupDto("d", "d", false), new ApiTokenPerimeterGroupDto("e", "e", false)
        };

        var (shown, hidden) = ApiTokenPerimeterRules.Chips(groups);

        Assert.Multiple(() =>
        {
            Assert.That(shown.Select(g => g.Id), Is.EqualTo(new[] { "b", "c", "d" }));
            Assert.That(hidden, Is.EqualTo(2));
        });
    }

    [Test]
    public void Reached_ShouldNameTheGroupsWithTheirObjectsAndADatacenterByItsNameOnly()
    {
        var text = ApiTokenPerimeterRules.Reached([new("dev", "dev", 4, false), new("dc", "Datacenter Paris", 0, true)], n => n + " objets");

        Assert.That(text, Is.EqualTo("dev (4 objets), Datacenter Paris"));
    }
}
