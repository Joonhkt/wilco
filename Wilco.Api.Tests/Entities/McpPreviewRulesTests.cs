using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Preview identifier of bulk actions through MCP: stable, sensitive to the slightest change, refused if stale.</summary>
[TestFixture]
public sealed class McpPreviewRulesTests
{
    [Test]
    public void Id_WhenTheSameItemsInAnotherOrder_ShouldGiveTheSameId()
    {
        var first = McpPreviewRules.Id("apply_tool", "dc1", ["101", "102", "103"], "stop", false);
        var second = McpPreviewRules.Id("apply_tool", "dc1", ["103", "101", "102"], "stop", false);

        Assert.Multiple(() =>
        {
            Assert.That(second, Is.EqualTo(first));
            Assert.That(first, Has.Length.EqualTo(McpPreviewRules.Length).And.Match("^[0-9a-f]+$"));
        });
    }

    /// <summary>Whoever knows the objects cannot compute it: only a preview shown to this key gives it.</summary>
    [Test]
    public void Id_WhenAnotherKeyAsks_ShouldGiveAnotherIdAndStayTheSameForTheSameKey()
    {
        static string Of(string key)
        {
            McpPreviewRules.BeginCall(key);
            return McpPreviewRules.Id("apply_tool", "dc1", ["101"], "stop", false);
        }

        var (first, again, other) = (Of("1"), Of("1"), Of("2"));
        McpPreviewRules.BeginCall();
        var plain = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("0:;10:apply_tool;3:dc1;4:stop;1:0;3:101;"u8))[..McpPreviewRules.Length];
        Assert.Multiple(() =>
        {
            Assert.That(again, Is.EqualTo(first).And.Not.EqualTo(other));
            Assert.That(McpPreviewRules.Id("apply_tool", "dc1", ["101"], "stop", false), Is.Not.EqualTo(plain));
            Assert.That(McpPreviewRules.Digest("a"), Is.EqualTo("ca978112ca1b"), "nom gardé : le même après un redémarrage");
        });
    }

    [Test]
    public void Id_WhenAnItemOrTheChoiceChanges_ShouldGiveAnotherId()
    {
        var id = McpPreviewRules.Id("apply_tool", "dc1", ["101", "102"], "stop", false);

        Assert.Multiple(() =>
        {
            Assert.That(McpPreviewRules.Id("apply_tool", "dc1", ["101", "104"], "stop", false), Is.Not.EqualTo(id));
            Assert.That(McpPreviewRules.Id("apply_tool", "dc1", ["101"], "stop", false), Is.Not.EqualTo(id));
            Assert.That(McpPreviewRules.Id("apply_tool", "dc1", ["101", "102"], "shutdown", false), Is.Not.EqualTo(id));
            Assert.That(McpPreviewRules.Id("apply_tool", "dc1", ["101", "102"], "stop", true), Is.Not.EqualTo(id));
            Assert.That(McpPreviewRules.Id("apply_tool", "dc2", ["101", "102"], "stop", false), Is.Not.EqualTo(id));
            Assert.That(McpPreviewRules.Id("preview_tool", "dc1", ["101", "102"], "stop", false), Is.Not.EqualTo(id));
            Assert.That(McpPreviewRules.Id("apply_tool", "dc1", ["101;102"], "stop", false), Is.Not.EqualTo(id), "deux objets ≠ un objet qui les colle");
        });
    }

    [Test]
    public void Apply_WhenThePreviewIdIsStale_ShouldRefuseAndGiveTheNewPreview()
    {
        var stale = McpPreviewRules.Id("apply_tool", "dc1", ["101", "102"], "stop", false);
        var current = McpPreviewRules.Id("apply_tool", "dc1", ["101", "102", "105"], "stop", false);
        // purge_storage: one more backup to remove since the preview, or another rule, changes the identifier.
        var seen = new global::Entities.Models.StoragePurgePreviewDto { Storage = "nas", Rule = "keep-last=3", Nodes = ["pve1"], RemoveCount = 2, Vms = [new() { VmId = 101, RemoveCount = 2 }] };
        var purge = InfraMcpRules.StoragePurgePreviewId("dc1", seen);
        // apply_sdn: one more pending change since the preview changes the identifier; an object without a change does not count in it.
        var sdn = new global::Entities.Models.SdnPageDto
        {
            Datacenter = new("dc1", "DC 1", global::Entities.Models.DatacenterProtection.Test),
            Vnets = [new() { Name = "v1", Zone = "z1", Change = global::Entities.Models.SdnChange.New }, new() { Name = "v0", Zone = "z1" }]
        };
        var sdnId = InfraMcpRules.SdnPreviewId("apply_sdn", "dc1", sdn);
        var sdnMore = sdn with { Zones = [new() { Name = "z1", Type = "simple", Change = global::Entities.Models.SdnChange.Changed }] };
        var vm = new global::Entities.Models.MaintenanceGuestDto { VmId = 101, Name = "web-01", Status = "running", Target = "pve2", Migratable = true };
        var node = new global::Entities.Models.MaintenancePreviewDto { Datacenter = new("dc1", "DC", global::Entities.Models.DatacenterProtection.Test), Node = "pve1", Guests = [vm] };
        var plan = new global::Entities.Models.ClusterPlanDto { Steps = [new() { Number = 1, Node = "pve1", Guests = [vm] }] };

        Assert.Multiple(() =>
        {
            Assert.That(McpPreviewRules.Check(InfraMcpRules.StoragePurgePreviewId("dc1", seen with { RemoveCount = 3 }), purge), Is.False);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.StoragePurgePreviewId("dc1", seen with { Rule = "keep-last=7" }), purge), Is.False);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.StoragePurgePreviewId("dc1", seen with { }), purge), Is.True);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.SdnPreviewId("apply_sdn", "dc1", sdnMore), sdnId), Is.False);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.SdnPreviewId("apply_sdn", "dc1", sdn with { Vnets = [sdn.Vnets[0]] }), sdnId), Is.True);
            Assert.That(InfraMcpRules.SdnPreview(sdnMore, sdnId, true, 100), Does.Contain(sdnId).And.Contain("zone z1 : Changed").And.Contain("vnet v1 : New"));
            // Nothing to do, no previewId offered.
            Assert.That(InfraMcpRules.SdnPreview(sdn with { Vnets = [sdn.Vnets[1]] }, sdnId, false, 100), Is.EqualTo(Messages.Mcp_SReseau_SdnNothing));
            Assert.That(InfraMcpRules.StoragePurgeAsk("dc1", seen with { Refusal = "rien à purger" }, false, 100), Does.Contain("rien à purger").And.Not.Contain(purge));
            Assert.That(McpPreviewRules.Check(current, stale), Is.False);
            Assert.That(McpPreviewRules.Check(current, null), Is.False);
            Assert.That(McpPreviewRules.Check(current, " " + current.ToUpperInvariant() + " "), Is.True);
            // A VM whose state or snapshot has changed since the preview makes it stale.
            Assert.That(McpPreviewRules.Check(InfraMcpRules.MassPreviewId("bulk_guests_power", "dc1", [new McpMassItem("web-01", 101, "running")]),
                InfraMcpRules.MassPreviewId("bulk_guests_power", "dc1", [new McpMassItem("web-01", 101, "stopped")])), Is.False);
            // Maintenance of a node (VM changing target) and of the whole cluster (a step blocked since the preview).
            Assert.That(McpPreviewRules.Check(InfraMcpRules.MaintenancePreviewId("start_maintenance", "dc1", node with { Guests = [vm with { Target = "pve3" }] }),
                InfraMcpRules.MaintenancePreviewId("start_maintenance", "dc1", node)), Is.False);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.MaintenancePreviewId("start_maintenance", "dc1", node with { }),
                InfraMcpRules.MaintenancePreviewId("start_maintenance", "dc1", node)), Is.True);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.ClusterPlanPreviewId("dc1", plan with { Verdict = global::Entities.Models.ClusterPlanVerdict.Impossible }, "Update"),
                InfraMcpRules.ClusterPlanPreviewId("dc1", plan, "Update")), Is.False);
            // Version upgrade of a node (validation expired, repository accepted); destination storages "node=storage".
            var major = new global::Entities.Models.NodeMajorUpgradeDto { Node = "pve1", From = "8", To = "9", ValidatedAt = DateTimeOffset.UtcNow };
            Assert.That(McpPreviewRules.Check(InfraMcpRules.MajorPreviewId("dc1", "pve1", major with { ValidatedAt = null }, []), InfraMcpRules.MajorPreviewId("dc1", "pve1", major, [])), Is.False);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.MajorPreviewId("dc1", "pve1", major, ["zabbix.list"]), InfraMcpRules.MajorPreviewId("dc1", "pve1", major, [])), Is.False);
            Assert.That(McpPreviewRules.Check(InfraMcpRules.MajorPreviewId("dc1", "pve1", major with { ValidatedAt = DateTimeOffset.UtcNow.AddMinutes(1) }, []),
                InfraMcpRules.MajorPreviewId("dc1", "pve1", major, [])), Is.True, "l'heure de la validation n'en fait pas partie, sa présence oui");
            Assert.That(InfraMcpRules.ArrivalStorages(["pve2=local-lvm", " pve3 = ssd "]), Is.EqualTo(new Dictionary<string, string> { ["pve2"] = "local-lvm", ["pve3"] = "ssd" }));
            Assert.That(InfraMcpRules.ArrivalStorages(["pve2"]), Is.Null);
            Assert.That(InfraMcpRules.ArrivalStorages(["pve2=a", "pve2=b"]), Is.Null);
        });
    }
}
