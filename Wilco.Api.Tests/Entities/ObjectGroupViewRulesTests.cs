using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Permissions › Objects screen: badges, loop-free selector, "given to", sentences of "Where is it used?".</summary>
[TestFixture]
public sealed class ObjectGroupViewRulesTests
{
    private static ObjectGroupDto Group(string id, string name, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = name, Members = members };

    private static ObjectGroupMemberDto Sub(string groupId, string label) => new() { Type = ObjectMemberType.Group, Id = groupId, Label = label };

    private static ObjectGroupMemberDto Vm(string id) => new() { Type = ObjectMemberType.Vm, Id = id, Label = id };

    private static Dictionary<string, ObjectGroupDto> Groups(params ObjectGroupDto[] groups) => groups.ToDictionary(g => g.Id);

    private static ObjectSearchResultDto Found(ObjectMemberType type, string id, string label, string? detail = null) => new(type, id, label, detail);

    [Test]
    public void Candidates_WhenAGroupWouldContainItself_ShouldKeepItWithTheReason()
    {
        var dev = Group("dev", "dev");
        var found = new[] { Found(ObjectMemberType.Group, "dev", "dev"), Found(ObjectMemberType.Vm, "lyon/101", "web1 (101)") };

        var rows = ObjectGroupViewRules.Candidates(found, Groups(dev), "dev", "dev", []);

        // The group itself is never offered; the VM is.
        Assert.That(rows.Select(r => r.Object.Id), Is.EqualTo(new[] { "lyon/101" }));
    }

    [Test]
    public void Candidates_WhenAGroupWouldCloseALoop_ShouldGiveTheChainNotTheButton()
    {
        // dev already contains tests; adding dev to tests closes the loop: "tests already contains dev, which contains tests".
        var dev = Group("dev", "dev", Sub("tests", "tests"));
        var tests = Group("tests", "tests");

        var rows = ObjectGroupViewRules.Candidates([Found(ObjectMemberType.Group, "dev", "dev")], Groups(dev, tests), "tests", "tests", []);

        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].Refusal, Does.Contain("tests").And.Contain("dev"));
    }

    [Test]
    public void Candidates_WhenTheGroupIsNew_ShouldStillDetectTheLoopOfAMemberAddedLater()
    {
        // New group "neuf": nothing to refuse as long as no group that would contain it exists.
        var other = Group("autre", "autre");

        var rows = ObjectGroupViewRules.Candidates([Found(ObjectMemberType.Group, "autre", "autre")], Groups(other), null, "neuf", []);

        Assert.That(rows.Single().Refusal, Is.Null);
    }

    [Test]
    public void Candidates_WhenAnObjectIsAlreadyAMember_ShouldNotOfferItAgain()
    {
        var rows = ObjectGroupViewRules.Candidates([Found(ObjectMemberType.Vm, "lyon/101", "web1"), Found(ObjectMemberType.Vm, "lyon/102", "web2")], Groups(),
            null, "x", [Vm("lyon/101")]);

        Assert.That(rows.Select(r => r.Object.Id), Is.EqualTo(new[] { "lyon/102" }));
    }

    [Test]
    public void Chips_WhenTheGroupHoldsMoreThanTheMax_ShouldKeepTheFirstOnesAndCountTheRest()
    {
        var group = Group("g", "g", Vm("a"), Vm("b"), Sub("s", "sous"), Vm("c"));

        var (shown, hidden) = ObjectGroupViewRules.Chips(group, 3);

        Assert.That(shown, Has.Count.EqualTo(3));
        Assert.That(hidden, Is.EqualTo(1));
    }

    [Test]
    public void LabelOf_WhenTheObjectHasADatacenter_ShouldAddItAfterTheName()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupViewRules.LabelOf(Found(ObjectMemberType.Pool, "lyon/dev", "dev", "Lyon")), Is.EqualTo("dev (Lyon)"));
            Assert.That(ObjectGroupViewRules.LabelOf(Found(ObjectMemberType.Vm, "lyon/101", "web1 (101)", "Lyon")), Is.EqualTo("web1 (101) · Lyon"));
            Assert.That(ObjectGroupViewRules.LabelOf(Found(ObjectMemberType.Group, "g", "dev")), Is.EqualTo("dev"));
        });
    }

    private static ObjectHolderDto Holder(ObjectHolderKind kind, string id, string name, string? role = null, string? owner = null, string via = "dev") => new()
    {
        Kind = kind, Id = id, Name = name, Role = role, Owner = owner, ViaGroupId = via, ViaGroupName = via
    };

    [Test]
    public void GivenText_WhenPeopleAndKeysHoldTheGroup_ShouldCountThemAndNameTheirGroups()
    {
        var holders = new[]
        {
            Holder(ObjectHolderKind.Person, "u1", "Zoé", "Opérateur infra"), Holder(ObjectHolderKind.Person, "u1", "Zoé", "Lecture infra"), Holder(ObjectHolderKind.Person, "u2", "Léo", "Lecture infra"),
            Holder(ObjectHolderKind.PeopleGroup, "g1", "Équipe Support", "Lecture infra"), Holder(ObjectHolderKind.Key, "7", "ci-deploy-dev", null, "Zoé")
        };

        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupViewRules.GivenText(holders), Is.EqualTo("Équipe Support, 2 personnes, 1 clé"));
            Assert.That(ObjectGroupViewRules.GivenText([]), Is.Empty);
        });
    }

    [Test]
    public void HoldersSentence_WhenAPersonAndAKeyHoldTheGroup_ShouldNameBothWithTheirRoleAndOwner()
    {
        var text = ObjectGroupViewRules.HoldersSentence(
        [
            Holder(ObjectHolderKind.Person, "u1", "Zoé Imbert", "Opérateur infra"), Holder(ObjectHolderKind.Key, "7", "ci-deploy-dev", null, "Zoé Imbert")
        ]);

        Assert.That(text, Does.Contain("Zoé Imbert (Opérateur infra)").And.Contain("la clé ci-deploy-dev de Zoé Imbert"));
    }

    [Test]
    public void HoldersSentence_WhenTheInterfaceIsEnglish_ShouldTranslateABuiltInRoleNameButNotACustomOne()
    {
        using var _ = new CultureScope(Languages.EnglishCulture);

        var text = ObjectGroupViewRules.HoldersSentence(
            [Holder(ObjectHolderKind.Person, "u1", "Zoé Imbert", "Opérateur infra"), Holder(ObjectHolderKind.Person, "u2", "Léa", "Astreinte lyon")]);

        Assert.That(text, Does.Contain("(Infra operator)").And.Contain("(Astreinte lyon)").And.Not.Contain("Opérateur infra"));
    }

    [Test]
    public void HolderReason_WhenTheGroupIsReachedByAParent_ShouldSayWhichGroupContainsWhat()
    {
        var usage = new ObjectUsageDto
        {
            Groups =
            [
                new ObjectUsageGroupDto { Id = "dev", Name = "dev", Chain = ["dev"] },
                new ObjectUsageGroupDto { Id = "eq", Name = "équipe-lyon", Chain = ["équipe-lyon", "dev"] }
            ]
        };

        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupViewRules.HolderReason(Holder(ObjectHolderKind.Person, "u1", "Zoé", "Opérateur infra", via: "dev"), usage), Is.EqualTo("Opérateur infra sur dev"));
            Assert.That(ObjectGroupViewRules.HolderReason(Holder(ObjectHolderKind.PeopleGroup, "g", "Équipe Lyon", "Lecture infra", via: "eq") with { ViaGroupName = "équipe-lyon" }, usage),
                Is.EqualTo("Lecture infra sur équipe-lyon, qui contient dev"));
            Assert.That(ObjectGroupViewRules.HolderReason(Holder(ObjectHolderKind.Key, "7", "ci", via: "dev"), usage), Is.EqualTo("resserrée à dev"));
        });
    }

    [Test]
    public void ChainText_WhenTheGroupContainsTheObjectByAnotherGroup_ShouldNameTheDetour()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupViewRules.ChainText(new ObjectUsageGroupDto { Id = "dev", Name = "dev", Chain = ["dev"] }), Is.EqualTo("dev"));
            Assert.That(ObjectGroupViewRules.ChainText(new ObjectUsageGroupDto { Id = "eq", Name = "équipe-lyon", Chain = ["équipe-lyon", "dev"] }), Is.EqualTo("équipe-lyon, par dev"));
        });
    }

    [Test]
    public void Icon_WhenAnyMemberType_ShouldGiveAnIcon()
    {
        Assert.That(Enum.GetValues<ObjectMemberType>().Select(ObjectGroupViewRules.Icon), Has.All.StartWith("bi-"));
        Assert.That(Enum.GetValues<ObjectMemberType>().Select(ObjectGroupViewRules.TypeName), Has.None.Empty);
    }

    [Test]
    public void Searchable_WhenThePickerListsWhatAGroupCanHold_ShouldOfferEveryNatureTheInventoryCanList()
    {
        // Like the objects of a firewall: node, PBS, firewall profile, lab and client are searched too.
        Assert.That(ObjectGroupRules.Searchable, Is.SupersetOf(new[]
        {
            ObjectMemberType.Group, ObjectMemberType.Datacenter, ObjectMemberType.Node, ObjectMemberType.Pool, ObjectMemberType.Vm, ObjectMemberType.Template,
            ObjectMemberType.Storage, ObjectMemberType.Network, ObjectMemberType.Iso, ObjectMemberType.PbsServer, ObjectMemberType.FirewallProfile,
            ObjectMemberType.LaboEnvironment, ObjectMemberType.Client, ObjectMemberType.Datastore, ObjectMemberType.DockerHost
        }));
        Assert.That(ObjectGroupRules.Searchable.Select(ObjectGroupViewRules.Icon), Has.All.StartWith("bi-"));
    }
}
