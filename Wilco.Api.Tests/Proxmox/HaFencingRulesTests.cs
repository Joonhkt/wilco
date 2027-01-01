using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>HA disarmed before a full shutdown (no. 30, PVE 9.1): state read in "fencing", offered only with resources, refused if quorum is at risk.</summary>
[TestFixture]
public sealed class HaFencingRulesTests
{
    private static JsonElement Status(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Test]
    public void ArmedState_WhenFencingItemPresentOrAbsent_ShouldReadItOrBeNull()
    {
        var armed = Status("""[{"type":"quorum","quorate":1},{"type":"fencing","armed-state":"armed"},{"type":"service","sid":"vm:100"}]""");
        var old = Status("""[{"type":"quorum","quorate":1},{"type":"service","sid":"vm:100"}]""");
        var empty = Status("""[{"type":"fencing","armed-state":"armed"}]""");

        Assert.Multiple(() =>
        {
            Assert.That(HaFencingRules.ArmedState(armed), Is.EqualTo("armed"));
            Assert.That(HaFencingRules.Offered(armed), Is.True);
            Assert.That(HaFencingRules.ArmedState(old), Is.Null, "PVE avant 9.1");
            Assert.That(HaFencingRules.Offered(old), Is.False);
            Assert.That(HaFencingRules.Offered(empty), Is.False, "aucune ressource HA : rien à désarmer");
            Assert.That(HaFencingRules.Offered(Status("""[{"type":"fencing","armed-state":"disarmed"},{"type":"service"}]""")), Is.False, "déjà désarmée");
            Assert.That(HaFencingRules.ArmedState(Status("{}")), Is.Null);
        });
    }

    [TestCase(true, 3, 3, true)]
    [TestCase(true, 2, 3, false)]
    [TestCase(false, 3, 3, false)]
    [TestCase(null, 3, 3, false)]
    [TestCase(true, 0, 0, false)]
    public void MayDisarm_WhenQuorumAtRisk_ShouldRefuse(bool? quorate, int online, int total, bool expected) =>
        Assert.That(HaFencingRules.MayDisarm(quorate, online, total), Is.EqualTo(expected));

    // HA state unreadable at re-arming = unknown, never "armed" (the intention is not erased).
    [TestCase(null, null, false)]
    [TestCase("disarmed", true, false)]
    [TestCase("disarming", true, false)]
    [TestCase("armed", false, true)]
    public void ArmNeeded_WhenStateIsUnreadable_ShouldBeUnknownNotArmed(string? state, bool? needed, bool back) =>
        Assert.That((HaFencingRules.ArmNeeded(state), HaFencingRules.BackArmed(state)), Is.EqualTo((needed, back)));

    // Which node its watchdog restarts when it loses the cluster, as in pve-ha-manager (LRM.pm).
    [TestCase("active", "active", "stopped", true)]
    [TestCase("lost_agent_lock", "active", "started", true)]
    [TestCase("wait_for_agent_lock", "active", "stopped", false)]
    [TestCase("wait_for_agent_lock", "active", "started", true)]
    [TestCase("wait_for_agent_lock", "disarm", "started", false)]
    [TestCase("maintenance", "maintenance", "migrate", true)]
    [TestCase("maintenance", "maintenance", "freeze", false)]
    public void Watched_WhenTheAgentIsActiveOrAResourceRuns_ShouldNameTheResources(string agent, string mode, string state, bool held)
    {
        var status = Status($$$"""
            {"lrm_status":{"pve1":{"state":"{{{agent}}}","mode":"{{{mode}}}"}},"manager_status":{"service_status":{
              "vm:102":{"node":"pve2","target":"pve1","state":"{{{state}}}"},
              "vm:101":{"node":"pve1","state":"{{{state}}}"},
              "vm:103":{"node":"pve2","state":"started"} } } }
            """);

        Assert.That(HaFencingRules.Watched(status, "pve1"), held ? Is.EqualTo(new[] { "vm:101", "vm:102" }) : Is.Null);
    }

    [Test]
    public void Watched_WhenTheLastResourceJustLeft_ShouldStayHeldWithoutAName()
    {
        Assert.That(HaFencingRules.Watched(Status("""{"lrm_status":{"pve1":{"state":"active"}},"manager_status":{}}"""), "pve1"), Is.Empty);
        Assert.That(HaFencingRules.Watched(Status("{}"), "pve1"), Is.Null, "no HA at all");
    }
}
