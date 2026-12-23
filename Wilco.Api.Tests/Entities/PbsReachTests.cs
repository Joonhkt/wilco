using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>PBS per datacenter: what a person can reach in the PBS servers.</summary>
[TestFixture]
public sealed class PbsReachTests
{
    private static AccessGrant G(ScopeType scope, string? id, string function = Capabilities.Pbs) => new(function, scope, id, null);

    private static readonly PbsLink[] _Links =
    [
        new("dc1", "pbs1", "store-a", ""),
        new("dc1", "pbs1", "store-b", "dc1"),
        new("dc2", "pbs1", "store-b", "dc2"),
        new("dc2", "pbs2", "store-z", "")
    ];

    [Test]
    public void Of_WhenGivenOnAll_ShouldCoverEverything()
    {
        var reach = PbsReach.Of([G(ScopeType.All, null)], Capabilities.Pbs, _Links);

        Assert.Multiple(() =>
        {
            Assert.That(reach.IsEverything, Is.True);
            Assert.That(reach.CoversServer("pbs9"), Is.True);
            Assert.That(reach.CoversDatastore("pbs9", "x"), Is.True);
        });
    }

    [Test]
    public void Of_WhenGivenOnAWholeDatacenter_ShouldReachOnlyTheDatastoresOfItsStorages()
    {
        var reach = PbsReach.Of([G(ScopeType.Datacenter, "dc1")], Capabilities.Pbs, _Links);

        Assert.Multiple(() =>
        {
            Assert.That(reach.TouchesServer("pbs1"), Is.True);
            Assert.That(reach.TouchesServer("pbs2"), Is.False, "pbs2 only written by dc2");
            Assert.That(reach.CoversServer("pbs1"), Is.False, "a datacenter never opens the server itself");
            Assert.That(reach.TouchesDatastore("pbs1", "store-a"), Is.True);
            Assert.That(reach.TouchesDatastore("pbs1", "store-c"), Is.False);
            Assert.That(reach.CoversDatastore("pbs1", "store-a"), Is.False, "never the whole datastore through a link");
            Assert.That(reach.CoversNamespace("pbs1", "store-a", ""), Is.True);
            Assert.That(reach.CoversNamespace("pbs1", "store-a", "other"), Is.False, "a root link covers the root only");
            Assert.That(reach.CoversNamespace("pbs1", "store-b", "dc1"), Is.True);
            Assert.That(reach.CoversNamespace("pbs1", "store-b", "dc1/sub"), Is.True);
            Assert.That(reach.CoversNamespace("pbs1", "store-b", "dc2"), Is.False, "the other datacenter's namespace");
            Assert.That(reach.CoversNamespace("pbs1", "store-b", "dc10"), Is.False, "prefix without the slash");
            Assert.That(reach.CoversNamespace("pbs1", "store-b", ""), Is.False);
        });
    }

    [Test]
    public void Of_WhenAServerIsMember_ShouldCoverItAndItsDatastores()
    {
        var reach = PbsReach.Of([G(ScopeType.PbsServer, "pbs2")], Capabilities.Pbs, _Links);

        Assert.Multiple(() =>
        {
            Assert.That(reach.CoversServer("pbs2"), Is.True);
            Assert.That(reach.CoversDatastore("pbs2", "any"), Is.True);
            Assert.That(reach.CoversNamespace("pbs2", "any", "a/b"), Is.True);
            Assert.That(reach.TouchesServer("pbs1"), Is.False);
        });
    }

    [Test]
    public void Of_WhenADatastoreIsMember_ShouldNeverOpenItsServer()
    {
        var reach = PbsReach.Of([G(ScopeType.Datastore, AccessRules.DatastoreScopeId("pbs1", "store-c"))], Capabilities.Pbs, _Links);

        Assert.Multiple(() =>
        {
            Assert.That(reach.TouchesServer("pbs1"), Is.True);
            Assert.That(reach.CoversServer("pbs1"), Is.False);
            Assert.That(reach.CoversDatastore("pbs1", "store-c"), Is.True);
            Assert.That(reach.CoversNamespace("pbs1", "store-c", "x"), Is.True);
            Assert.That(reach.TouchesDatastore("pbs1", "store-a"), Is.False, "no datacenter grant: links ignored");
        });
    }

    [Test]
    public void Of_WhenANamespaceIsMember_ShouldTouchTheDatastoreButNotCoverIt()
    {
        var reach = PbsReach.Of([G(ScopeType.Datastore, AccessRules.DatastoreScopeId("pbs1", "store-c", "team"))], Capabilities.Pbs, []);

        Assert.Multiple(() =>
        {
            Assert.That(reach.TouchesDatastore("pbs1", "store-c"), Is.True);
            Assert.That(reach.CoversDatastore("pbs1", "store-c"), Is.False);
            Assert.That(reach.CoversNamespace("pbs1", "store-c", "team/a"), Is.True);
            Assert.That(reach.CoversNamespace("pbs1", "store-c", ""), Is.False);
        });
    }

    [Test]
    public void Of_WhenTheFunctionIsGivenElsewhere_ShouldReachNothing()
    {
        var reach = PbsReach.Of([G(ScopeType.Datacenter, "dc1", Capabilities.PbsOperate), G(ScopeType.Pool, "dc1/acme")], Capabilities.Pbs, _Links);

        Assert.Multiple(() =>
        {
            Assert.That(reach.IsEmpty, Is.True);
            Assert.That(reach.TouchesServer("pbs1"), Is.False);
        });
    }

    [Test]
    public void Groups_WhenReachedByALink_ShouldKeepTheCoveredNamespacesOnly()
    {
        var reach = PbsReach.Of([G(ScopeType.Datacenter, "dc1")], Capabilities.Pbs, _Links);
        PbsGroupDto[] groups =
        [
            new() { BackupType = "vm", BackupId = "100", Namespace = "dc1" },
            new() { BackupType = "vm", BackupId = "100", Namespace = "dc2" },
            new() { BackupType = "vm", BackupId = "101", Namespace = "" }
        ];

        Assert.That(reach.Groups("pbs1", "store-b", groups).Select(g => g.Namespace), Is.EqualTo(new[] { "dc1" }));
    }

    [Test]
    public void Grants_WhenAGroupHoldsAWholeDatacenter_ShouldOpenPbsOnThatDatacenter()
    {
        var groups = new Dictionary<string, ObjectGroupDto>
        {
            ["g1"] = new()
            {
                Id = "g1", Name = "Paris", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Datacenter, Id = "dc1", Label = "Paris" }]
            }
        };
        var assignments = new[] { new AssignmentDto { PrincipalId = "p", Profile = "r", ScopeType = ScopeType.Group, ScopeId = "g1" } };
        var roles = new Dictionary<string, IReadOnlyList<string>> { ["r"] = [Capabilities.Pbs, Capabilities.PbsOperate] };

        var grants = AccessRules.Grants(assignments, roles, groups);

        Assert.Multiple(() =>
        {
            Assert.That(grants.Any(g => g is { Capability: Capabilities.Pbs, ScopeType: ScopeType.Datacenter, ScopeId: "dc1" }), Is.True);
            Assert.That(grants.Any(g => g is { Capability: Capabilities.PbsOperate, ScopeType: ScopeType.Datacenter, ScopeId: "dc1" }), Is.True);
            Assert.That(grants.Any(g => g.ScopeType == ScopeType.All), Is.False);
        });
    }
}
