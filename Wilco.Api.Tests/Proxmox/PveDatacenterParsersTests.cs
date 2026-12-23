using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Pools read from Proxmox and the form of an HA rule between resources.</summary>
[TestFixture]
public sealed class PveDatacenterParsersTests
{
    [Test]
    public void Pool_WhenMembersMixVmsAndStoragesPerNode_ShouldKeepEachOnce()
    {
        var pool = PoolParsers.Pool("delta", new PvePool
        {
            Comment = "  Serveurs du client Delta ",
            Members =
            [
                new PvePoolMember { Type = "qemu", Vmid = 102, Name = "db-demo1", Node = "pve2" },
                new PvePoolMember { Type = "lxc", Vmid = 101, Name = "app-demo1", Node = "pve1" },
                new PvePoolMember { Type = "storage", Storage = "nas-delta", Node = "pve1" },
                new PvePoolMember { Type = "storage", Storage = "nas-delta", Node = "pve2" }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(pool.Comment, Is.EqualTo("Serveurs du client Delta"));
            Assert.That(pool.Vms.Select(v => v.VmId), Is.EqualTo(new[] { 101, 102 }));
            Assert.That(pool.Storages, Is.EqualTo(new[] { "nas-delta" }));
        });
    }

    [Test]
    public void Pool_WhenNoMembers_ShouldBeEmpty() =>
        Assert.That(PoolParsers.Pool("vide", new PvePool()).Vms, Is.Empty);

    [Test]
    public void HaRuleForm_WhenResourceAffinity_ShouldWriteAffinityWithoutNodesNorStrict()
    {
        var request = new HaRuleRequest
        {
            Name = "separes-lima", Kind = HaRuleKinds.Resource, Affinity = HaRuleKinds.Apart, Resources = ["vm:107", "vm:108"], Comment = "Frontaux",
            Enabled = false, Strict = true, Nodes = [new HaNodePriorityDto("pve1", 1)]
        };

        var form = ClusterConfigParsers.HaRuleForm(request, isCreate: true).ToDictionary(p => p.Key, p => p.Value);

        Assert.That(form, Is.EquivalentTo(new Dictionary<string, string?>
        {
            ["rule"] = "separes-lima", ["type"] = "resource-affinity", ["affinity"] = "negative", ["resources"] = "vm:107,vm:108", ["comment"] = "Frontaux",
            ["disable"] = "1"
        }));
    }

    [Test]
    public void Request_WhenResourceRuleRead_ShouldKeepKindAffinityAndState()
    {
        var request = ClusterConfigParsers.Request(new HaPlacementDto
        {
            Name = "ensemble-delta", Kind = HaRuleKinds.Resource, Affinity = HaRuleKinds.Together, Disabled = true, Comment = "App et base", Resources = ["vm:101", "vm:102"]
        });

        Assert.That((request.Kind, request.Affinity, request.Enabled, request.Comment), Is.EqualTo((HaRuleKinds.Resource, HaRuleKinds.Together, false, "App et base")));
    }
}
