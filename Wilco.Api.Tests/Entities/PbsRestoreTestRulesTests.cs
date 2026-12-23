using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PbsRestoreTestRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LinkedNets_WhenSomeCardsPlugged_ShouldListThemOnly", LinkedNets_WhenSomeCardsPlugged_ShouldListThemOnly),
            ("FreshName_WhenListedNameIsFallback_ShouldTakeConfigName", FreshName_WhenListedNameIsFallback_ShouldTakeConfigName),
            ("Orphans_WhenOldMarkedVmsLeft_ShouldListMarkedOnlyAndNeverOthers", Orphans_WhenOldMarkedVmsLeft_ShouldListMarkedOnlyAndNeverOthers),
            ("""AgentEnabled_WhenAgentLineGiven_ShouldReadIt ("1", true)""", () => AgentEnabled_WhenAgentLineGiven_ShouldReadIt("1", true)),
            ("""AgentEnabled_WhenAgentLineGiven_ShouldReadIt ("enabled=1,fstrim_cloned_disks=1", true)""", () => AgentEnabled_WhenAgentLineGiven_ShouldReadIt("enabled=1,fstrim_cloned_disks=1", true)),
            ("""AgentEnabled_WhenAgentLineGiven_ShouldReadIt ("1,fstrim_cloned_disks=1", true)""", () => AgentEnabled_WhenAgentLineGiven_ShouldReadIt("1,fstrim_cloned_disks=1", true)),
            ("""AgentEnabled_WhenAgentLineGiven_ShouldReadIt ("0", false)""", () => AgentEnabled_WhenAgentLineGiven_ShouldReadIt("0", false)),
            ("AgentEnabled_WhenAgentLineGiven_ShouldReadIt (null, false)", () => AgentEnabled_WhenAgentLineGiven_ShouldReadIt(null, false)),
            ("MarkerName_WhenGuid_ShouldBeMarkedDnsName", MarkerName_WhenGuid_ShouldBeMarkedDnsName),
            ("UnplugPlan_WhenTheCopyIsProtected_ShouldLiftProtectionBeforeAnyNetworkCard", UnplugPlan_WhenTheCopyIsProtected_ShouldLiftProtectionBeforeAnyNetworkCard),
            ("Status_WhenStagesReached_ShouldGiveOutcomeAndStage (true, true, true, true, PbsRestoreTestStatus.Ok, null)", () => Status_WhenStagesReached_ShouldGiveOutcomeAndStage(true, true, true, true, PbsRestoreTestStatus.Ok, null)),
            ("""Status_WhenStagesReached_ShouldGiveOutcomeAndStage (false, false, false, false, PbsRestoreTestStatus.Failed, "restore")""", () => Status_WhenStagesReached_ShouldGiveOutcomeAndStage(false, false, false, false, PbsRestoreTestStatus.Failed, "restore")),
            ("""Status_WhenStagesReached_ShouldGiveOutcomeAndStage (true, false, false, false, PbsRestoreTestStatus.Failed, "network")""", () => Status_WhenStagesReached_ShouldGiveOutcomeAndStage(true, false, false, false, PbsRestoreTestStatus.Failed, "network")),
            ("""Status_WhenStagesReached_ShouldGiveOutcomeAndStage (true, true, false, false, PbsRestoreTestStatus.Failed, "start")""", () => Status_WhenStagesReached_ShouldGiveOutcomeAndStage(true, true, false, false, PbsRestoreTestStatus.Failed, "start")),
            ("""Status_WhenStagesReached_ShouldGiveOutcomeAndStage (true, true, true, false, PbsRestoreTestStatus.Failed, "agent")""", () => Status_WhenStagesReached_ShouldGiveOutcomeAndStage(true, true, true, false, PbsRestoreTestStatus.Failed, "agent")),
            ("Target_WhenNodeHasAllOriginStorages_ShouldKeepOrigin", Target_WhenNodeHasAllOriginStorages_ShouldKeepOrigin),
            ("Target_WhenOriginStorageMissing_ShouldTakeNodeStorage", Target_WhenOriginStorageMissing_ShouldTakeNodeStorage),
            ("""IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker ("wilco-test-restau-abc", "wilco-test-restau-abc", true)""", () => IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker("wilco-test-restau-abc", "wilco-test-restau-abc", true)),
            ("""IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker ("compta", "wilco-test-restau-abc", false)""", () => IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker("compta", "wilco-test-restau-abc", false)),
            ("""IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker (null, "wilco-test-restau-abc", false)""", () => IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker(null, "wilco-test-restau-abc", false)),
            ("""IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker ("wilco-test-restau-", "wilco-test-restau-", false)""", () => IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker("wilco-test-restau-", "wilco-test-restau-", false)),
            ("""IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker ("compta", "compta", false)""", () => IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker("compta", "compta", false)),
            ("""IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds (150, "104", true)""", () => IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds(150, "104", true)),
            ("""IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds (104, "104", false)""", () => IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds(104, "104", false)),
            ("""IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds (120, "104", false)""", () => IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds(120, "104", false)),
            ("""IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds (99, "104", false)""", () => IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds(99, "104", false)),
            ("GoneAttempts_WhenSecondsGiven_ShouldReadOncePerPollAndAtLeastOnce", GoneAttempts_WhenSecondsGiven_ShouldReadOncePerPollAndAtLeastOnce),
            ("Target_WhenNoNode_ShouldBeNull", Target_WhenNoNode_ShouldBeNull),
            ("""Took_WhenDurationGiven_ShouldBeReadable (45, "45 s")""", () => Took_WhenDurationGiven_ShouldBeReadable(45, "45 s")),
            ("""Took_WhenDurationGiven_ShouldBeReadable (125, "2 min 05 s")""", () => Took_WhenDurationGiven_ShouldBeReadable(125, "2 min 05 s")));

        void LinkedNets_WhenSomeCardsPlugged_ShouldListThemOnly()
        {
            var config = new Dictionary<string, string?>
            {
                ["net0"] = "virtio=AA:BB:CC:DD:EE:FF,bridge=vmbr0,link_down=1",
                ["net1"] = "virtio,bridge=vmbr1",
                ["net2"] = "virtio,bridge=vmbr2,link_down=0",
                ["netmask"] = "x",
                ["name"] = "vm"
            };

            Assert.That(PbsRestoreTestRules.LinkedNets(config), Is.EqualTo(new[] { "net1", "net2" }));
        }

        void AgentEnabled_WhenAgentLineGiven_ShouldReadIt(string? agent, bool expected)
        {
            var config = new Dictionary<string, string?>();
            if (agent is not null)
                config["agent"] = agent;

            Assert.That(PbsRestoreTestRules.AgentEnabled(config), Is.EqualTo(expected));
        }

        void MarkerName_WhenGuid_ShouldBeMarkedDnsName()
        {
            var name = PbsRestoreTestRules.MarkerName("1A2B3C4D-5E6F-7a8b-9c0d-e1f2a3b4c5d6");

            Assert.That(name, Is.EqualTo("wilco-test-restau-1a2b3c4d5e6f"));
            Assert.That(name.Length, Is.LessThanOrEqualTo(63));
        }

        void UnplugPlan_WhenTheCopyIsProtected_ShouldLiftProtectionBeforeAnyNetworkCard()
        {
            var config = new Dictionary<string, string?> { ["protection"] = "1", ["net0"] = "virtio=AA:BB,bridge=vmbr0", ["net1"] = "virtio=CC:DD,bridge=vmbr1,link_down=1" };

            // Protection first: a network failure must never leave a temporary VM that deletion refuses.
            Assert.That(PbsRestoreTestRules.UnplugPlan(config), Is.EqualTo(new[] { "protection", "net0" }));
        }

        void Status_WhenStagesReached_ShouldGiveOutcomeAndStage(bool restored, bool unplugged, bool started, bool answered, PbsRestoreTestStatus status,
        string? stage)
        {
            Assert.That(PbsRestoreTestRules.Status(restored, unplugged, started, answered), Is.EqualTo(status));
            Assert.That(PbsRestoreTestRules.FailedStage(restored, unplugged, started, answered), Is.EqualTo(stage));
        }

        void Target_WhenNodeHasAllOriginStorages_ShouldKeepOrigin()
        {
            var options = Options(["local-lvm"], Storage("pve1", "local-lvm"), Storage("pve2", "ceph"));

            Assert.That(PbsRestoreTestRules.Target(options), Is.EqualTo(("pve1", "")));
        }

        void Target_WhenOriginStorageMissing_ShouldTakeNodeStorage()
        {
            var options = Options(["nas"], Storage("pve1", "local-lvm"), Storage("pve2", "ceph"));

            Assert.That(PbsRestoreTestRules.Target(options), Is.EqualTo(("pve1", "local-lvm")));
        }

        void IsOurs_WhenNameGiven_ShouldMatchOnlyTheExactMarker(string? name, string marker, bool expected) =>
            Assert.That(PbsRestoreTestRules.IsOurs(name, marker), Is.EqualTo(expected));

        void IsSafeVmId_WhenCandidateGiven_ShouldRefuseOriginAndTakenIds(int candidate, string backupId, bool expected) =>
            Assert.That(PbsRestoreTestRules.IsSafeVmId(candidate, backupId, [100, 104, 120]), Is.EqualTo(expected));

        void GoneAttempts_WhenSecondsGiven_ShouldReadOncePerPollAndAtLeastOnce()
        {
            var poll = TimeSpan.FromSeconds(5);
            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreTestRules.GoneAttempts(30, poll), Is.EqualTo(6), "défaut : 6 lectures, comme avant");
                Assert.That(PbsRestoreTestRules.GoneAttempts(32, poll), Is.EqualTo(7));
                Assert.That(PbsRestoreTestRules.GoneAttempts(1, poll), Is.EqualTo(1));
            });
        }

        void Target_WhenNoNode_ShouldBeNull() =>
            Assert.That(PbsRestoreTestRules.Target(new PbsRestoreOptionsDto { DatacenterId = "dc", DatacenterName = "DC", Storage = "pbs", VolId = "v" }), Is.Null);

        void FreshName_WhenListedNameIsFallback_ShouldTakeConfigName()
        {
            Assert.That(PbsRestoreTestRules.FreshName("qemu-110", "wilco-test-restau-abc"), Is.EqualTo("wilco-test-restau-abc"));
            Assert.That(PbsRestoreTestRules.FreshName("compta", null), Is.EqualTo("compta"));
            Assert.That(PbsRestoreTestRules.IsOurs(PbsRestoreTestRules.FreshName("qemu-110", "wilco-test-restau-abc"), "wilco-test-restau-abc"), Is.True);
        }

        void Orphans_WhenOldMarkedVmsLeft_ShouldListMarkedOnlyAndNeverOthers()
        {
            var listed = new (int, string?)[] { (110, "wilco-test-restau-aaa"), (111, "wilco-test-restau-bbb"), (112, "compta"), (113, null), (114, "wilco-test-restau-"), (115, "wilco-test-restau-ccc") };
            Assert.That(PbsRestoreTestRules.Orphans(listed, [111], 115), Is.EqualTo(new[] { (110, "wilco-test-restau-aaa") }));
        }

        void Took_WhenDurationGiven_ShouldBeReadable(int seconds, string expected) =>
            Assert.That(PbsRestoreTestRules.Took(TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));
    }

    private static PbsRestoreOptionsDto Options(IReadOnlyList<string> origins, params StorageSummary[] storages) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", Storage = "pbs", VolId = "v", Nodes = ["pve1", "pve2"], OriginStorages = origins, Storages = storages
    };

    private static StorageSummary Storage(string node, string name) => new() { DatacenterId = "dc", Storage = name, Node = node };
}
