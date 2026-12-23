using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Holes in object groups: storage of a migration and of its choices, PCI/USB mapping, storages chosen for local
///     disks of a member node maintenance. The whole datacenter is never restricted.
/// </summary>
[TestFixture]
public sealed class ResourceScopeGapsTests
{
    private static AccessScope Scope(string function, params AccessGrant[] grants) => AccessScope.Of(grants, function);

    private static AccessGrant Grant(string function, ScopeType type, string id) => new(function, type, id, null);

    private static readonly AccessScope _Limited = Scope(Capabilities.VmMigrate, Grant(Capabilities.VmMigrate, ScopeType.Pool, AccessRules.PoolScopeId("dc", "acme")),
        Grant(Capabilities.VmMigrate, ScopeType.Storage, AccessRules.StorageScopeId("dc", "ceph-vm")));

    private static readonly AccessScope _Whole = Scope(Capabilities.VmMigrate, Grant(Capabilities.VmMigrate, ScopeType.Datacenter, "dc"));

    private static StorageSummary Storage(string name) => new() { DatacenterId = "dc", Storage = name, Node = "pve2" };

    private static MigrationPlanDto Plan() => new()
    {
        SourceNode = "pve1", TargetStorages = ["ceph-vm", "nfs"],
        Candidates =
        [
            new MigrationCandidate
            {
                Node = "pve2", TargetStorages = ["local-lvm", "ceph-vm", "nfs"], DefaultTargetStorage = "local-lvm",
                StorageChoices = [Storage("local-lvm"), Storage("ceph-vm"), Storage("nfs")]
            },
            new MigrationCandidate { Node = "pve3", TargetStorages = ["ceph-vm"], DefaultTargetStorage = "ceph-vm" }
        ]
    };

    [Test]
    public void MigrationPlan_WhenTheCallerIsLimitedToGroups_ShouldOfferOnlyHerStorages()
    {
        var plan = ResourceScopeRules.MigrationPlan(Plan(), _Limited, "dc");

        Assert.Multiple(() =>
        {
            Assert.That(plan.TargetStorages, Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(plan.Candidates[0].TargetStorages, Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(plan.Candidates[0].StorageChoices.Select(s => s.Storage), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(plan.Candidates[0].DefaultTargetStorage, Is.EqualTo("ceph-vm"), "défaut hors de ses groupes → le premier des siens");
            Assert.That(plan.Candidates[1].DefaultTargetStorage, Is.EqualTo("ceph-vm"));
        });
    }

    [Test]
    public void MigrationPlan_WhenTheCallerHasTheWholeDatacenter_ShouldStayUnchanged()
    {
        var original = Plan();

        Assert.That(ResourceScopeRules.MigrationPlan(original, _Whole, "dc"), Is.SameAs(original));
    }

    [Test]
    public void MigrationStorages_WhenGiven_ShouldListTheTargetAndEveryMappedStorage()
    {
        var request = new MigrateRequest { TargetStorage = "nfs", StorageMap = new Dictionary<string, string> { ["local-lvm"] = "ceph-vm", ["zfs"] = " " } };

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.MigrationStorages(request), Is.EquivalentTo(new[] { "nfs", "ceph-vm" }));
            Assert.That(ResourceScopeRules.MigrationStorages(new MigrateRequest()), Is.Empty, "sans stockage choisi : rien à vérifier");
        });
    }

    [Test]
    public void CoversMapping_WhenTheCallerIsLimited_ShouldNeedTheMappingRightOnTheNodeOfTheVm()
    {
        var config = Scope(Capabilities.VmConfig, Grant(Capabilities.VmConfig, ScopeType.Pool, AccessRules.PoolScopeId("dc", "acme")));
        var wholeConfig = Scope(Capabilities.VmConfig, Grant(Capabilities.VmConfig, ScopeType.Datacenter, "dc"));
        var nodeRight = Scope(Capabilities.NodesMaintenance, Grant(Capabilities.NodesMaintenance, ScopeType.Node, AccessRules.NodeScopeId("dc", "pve1")));

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.CoversMapping(config, AccessScope.Nothing, "dc", "pve1"), Is.False);
            Assert.That(ResourceScopeRules.CoversMapping(config, nodeRight, "dc", "pve1"), Is.True);
            Assert.That(ResourceScopeRules.CoversMapping(config, nodeRight, "dc", "pve2"), Is.False);
            Assert.That(ResourceScopeRules.CoversMapping(wholeConfig, AccessScope.Nothing, "dc", "pve2"), Is.True);
        });
    }

    [Test]
    public void StorageRefused_WhenANodeMemberChoosesAStorageOutsideHerGroups_ShouldNameIt()
    {
        var maintain = Scope(Capabilities.NodesMaintenance, Grant(Capabilities.NodesMaintenance, ScopeType.Node, AccessRules.NodeScopeId("dc", "pve1")),
            Grant(Capabilities.NodesMaintenance, ScopeType.Storage, AccessRules.StorageScopeId("dc", "ceph-vm")));
        var whole = Scope(Capabilities.NodesMaintenance, Grant(Capabilities.NodesMaintenance, ScopeType.Datacenter, "dc"));
        var arrival = new MaintenanceRequest { ArrivalStorages = new Dictionary<string, string> { ["pve2"] = "local-lvm" } };
        var moves = new MaintenanceRequest { LocalDiskMoves = new Dictionary<int, string> { [101] = "nfs" } };
        var inside = new MaintenanceRequest { ArrivalStorages = new Dictionary<string, string> { ["pve2"] = "ceph-vm" } };

        Assert.Multiple(() =>
        {
            Assert.That(NodeMaintenanceRules.StorageRefused(arrival, maintain, "dc"), Is.EqualTo("local-lvm"));
            Assert.That(NodeMaintenanceRules.StorageRefused(moves, maintain, "dc"), Is.EqualTo("nfs"));
            Assert.That(NodeMaintenanceRules.StorageRefused(inside, maintain, "dc"), Is.Null);
            Assert.That(NodeMaintenanceRules.StorageRefused(arrival, whole, "dc"), Is.Null);
        });
    }
}
