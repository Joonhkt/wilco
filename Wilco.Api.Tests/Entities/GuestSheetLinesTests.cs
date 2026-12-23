using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Lines added to the MCP sheet of a VM: one line per topic, "—" for what is absent, defaults written, nothing from QEMU for a container.</summary>
[TestFixture]
public sealed class GuestSheetLinesTests
{
    private static GuestSheetFacts Qemu(Dictionary<string, string>? config = null, GuestHaFact? ha = null, bool haReadable = true,
        IReadOnlyList<GuestHaRuleFact>? rules = null, string sid = "vm:104") =>
        new(false, sid, config ?? [], ha, haReadable, rules ?? []);

    private static GuestSheetFacts Lxc(Dictionary<string, string>? config = null) => new(true, "ct:200", config ?? [], null, true, []);

    private static readonly Dictionary<string, string> _Windows = new()
    {
        ["cpu"] = "host", ["numa"] = "1", ["cpuunits"] = "200", ["balloon"] = "2048", ["tags"] = "prod;windows",
        ["scsi0"] = "ceph-vm:vm-104-disk-0,cache=writeback,iothread=1,aio=native,discard=on,ssd=1,size=100G",
        ["efidisk0"] = "ceph-vm:vm-104-disk-1,efitype=4m,pre-enrolled-keys=1,size=4M",
        ["tpmstate0"] = "ceph-vm:vm-104-disk-2,version=v2.0,size=4M"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Sheet_WhenFactsAreAdded_ShouldKeepEveryExistingLineAsIsAndAppendSixAfterThem", Sheet_WhenFactsAreAdded_ShouldKeepEveryExistingLineAsIsAndAppendSixAfterThem),
            ("Affinity_WhenNodeAndResourceRulesCiteTheVm_ShouldListBoth", Affinity_WhenNodeAndResourceRulesCiteTheVm_ShouldListBoth),
            ("Disks_WhenAContainer_ShouldHaveNoQemuOption", Disks_WhenAContainer_ShouldHaveNoQemuOption),
            ("Memory_WhenAContainer_ShouldGiveSwapAndNoBalloon", Memory_WhenAContainer_ShouldGiveSwapAndNoBalloon),
            ("Tags_WhenSet_ShouldBeWrittenAsProxmoxStoresThem", Tags_WhenSet_ShouldBeWrittenAsProxmoxStoresThem),
            ("Disks_WhenAWindowsVmHasEfiAndTpm_ShouldListTheOptionsOfEachDisk", Disks_WhenAWindowsVmHasEfiAndTpm_ShouldListTheOptionsOfEachDisk),
            ("Disks_WhenALinuxDiskHasNoOption_ShouldWriteTheDefaults", Disks_WhenALinuxDiskHasNoOption_ShouldWriteTheDefaults),
            ("Ha_WhenManagedByANodeAffinityRule_ShouldGiveStateRuleAndLimits", Ha_WhenManagedByANodeAffinityRule_ShouldGiveStateRuleAndLimits),
            ("Affinity_WhenARuleIsDisabled_ShouldSayIt", Affinity_WhenARuleIsDisabled_ShouldSayIt),
            ("Cpu_WhenTheTypeCarriesFlags_ShouldKeepTheTypeAndTheLimitOnly", Cpu_WhenTheTypeCarriesFlags_ShouldKeepTheTypeAndTheLimitOnly),
            ("Ha_WhenManagedByAGroupWithNoLimitSet_ShouldGiveTheGroupAndTheDefaultLimits", Ha_WhenManagedByAGroupWithNoLimitSet_ShouldGiveTheGroupAndTheDefaultLimits),
            ("Cpu_WhenAWindowsVmSetsItsCpu_ShouldWriteTypeNumaLimitAndUnits", Cpu_WhenAWindowsVmSetsItsCpu_ShouldWriteTypeNumaLimitAndUnits),
            ("Cpu_WhenNothingIsSet_ShouldWriteTheProxmoxDefaults", Cpu_WhenNothingIsSet_ShouldWriteTheProxmoxDefaults),
            ("Cpu_WhenAContainer_ShouldHaveNoTypeNorNuma", Cpu_WhenAContainer_ShouldHaveNoTypeNorNuma),
            ("Memory_WhenBalloonIsSet_ShouldGiveItsMinimum", Memory_WhenBalloonIsSet_ShouldGiveItsMinimum),
            ("Memory_WhenBalloonIsZero_ShouldSayDisabled", Memory_WhenBalloonIsZero_ShouldSayDisabled),
            ("Memory_WhenBalloonIsAbsent_ShouldSayActiveWithMinEqualToMemory", Memory_WhenBalloonIsAbsent_ShouldSayActiveWithMinEqualToMemory),
            ("Disks_WhenNoDisk_ShouldWriteTheDash", Disks_WhenNoDisk_ShouldWriteTheDash),
            ("Ha_WhenManagedWithNeitherGroupNorRule_ShouldWriteTheDash", Ha_WhenManagedWithNeitherGroupNorRule_ShouldWriteTheDash),
            ("Ha_WhenTheVmIsNotInTheHa_ShouldSayNotManaged", Ha_WhenTheVmIsNotInTheHa_ShouldSayNotManaged),
            ("Ha_WhenTheResourcesCannotBeRead_ShouldSayUnreadableNeverNotManaged", Ha_WhenTheResourcesCannotBeRead_ShouldSayUnreadableNeverNotManaged),
            ("Affinity_WhenNoRuleCitesTheVm_ShouldWriteTheDash", Affinity_WhenNoRuleCitesTheVm_ShouldWriteTheDash),
            ("Affinity_WhenTheRulesCannotBeRead_ShouldSayUnreadable", Affinity_WhenTheRulesCannotBeRead_ShouldSayUnreadable));

        void Sheet_WhenFactsAreAdded_ShouldKeepEveryExistingLineAsIsAndAppendSixAfterThem()
        {
            var detail = new GuestDetailDto
            {
                Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test),
                Summary = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 104, Name = "win", Status = "running", Type = GuestType.Qemu, Node = "pve1" },
                Cores = 4, MemoryMb = 8192, HaManaged = true, HaState = "started",
                Disks = [new GuestDisk { Key = "scsi0", Storage = "ceph-vm", Size = "100G" }, new GuestDisk { Key = "ide2", IsCdrom = true }],
                AllowedActions = [PowerAction.Shutdown]
            };

            var before = InfraMcpRules.Sheet(detail, null, "droits");
            var after = InfraMcpRules.Sheet(detail, null, "droits", Qemu(_Windows, new GuestHaFact("started", null, null, null)));
            var added = after[before.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries);

            Assert.Multiple(() =>
            {
                Assert.That(before, Does.Contain("Ressources : sockets 1, cœurs 4, RAM 8,0 Go ; disques : scsi0 ceph-vm 100G").And.Contain("HA : started"));
                Assert.That(after, Does.StartWith(before), "les lignes existantes, octet pour octet");
                Assert.That(added.Select(l => l.Split(" :", 2)[0]), Is.EqualTo(new[] { "CPU", "Mémoire", "Disques détail", "Tags", "HA détail", "Affinité" }));
                Assert.That(added[2], Is.EqualTo("Disques détail : scsi0 cache=writeback iothread=1 aio=native discard=on ssd=1"), "disque optique laissé de côté");
            });
        }

        void Affinity_WhenNodeAndResourceRulesCiteTheVm_ShouldListBoth()
        {
            GuestHaRuleFact[] rules =
            [
                new("regle-x", "node-affinity", "vm:104", "pve-node-11:2,pve-node-12:1", 1, false, null),
                new("ensemble", "resource-affinity", "vm:104,vm:105", null, null, false, "positive"),
                new("autre", "node-affinity", "vm:300", "pve-node-11", 0, false, null)
            ];

            Assert.That(GuestSheetLines.Affinity(Qemu(rules: rules)), Is.EqualTo(
                "Affinité : node-affinity \"regle-x\" (pve-node-11:2, pve-node-12:1, strict 1) ; resource-affinity \"ensemble\" (positive : vm:104, vm:105)"));
        }

        void Disks_WhenAContainer_ShouldHaveNoQemuOption()
        {
            var line = GuestSheetLines.Disks(Lxc(new() { ["rootfs"] = "local-lvm:vm-200-disk-0,size=8G", ["mp0"] = "local-lvm:vm-200-disk-1,mountoptions=noatime,ro=1,size=1G" }),
                ["rootfs", "mp0"]);

            Assert.Multiple(() =>
            {
                Assert.That(line, Is.EqualTo("Disques détail : rootfs ro=0 mountoptions=— ; mp0 ro=1 mountoptions=noatime"));
                Assert.That(line, Does.Not.Contain("cache").And.Not.Contain("iothread").And.Not.Contain("aio"));
            });
        }

        void Memory_WhenAContainer_ShouldGiveSwapAndNoBalloon()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetLines.Memory(Lxc(new() { ["swap"] = "1024", ["balloon"] = "0" })), Is.EqualTo("Mémoire : swap 1024 Mio"));
                Assert.That(GuestSheetLines.Memory(Lxc()), Is.EqualTo("Mémoire : swap 512 Mio"), "défaut de Proxmox écrit");
            });
        }

        void Tags_WhenSet_ShouldBeWrittenAsProxmoxStoresThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetLines.Tags(Qemu(_Windows)), Is.EqualTo("Tags : prod;windows"));
                Assert.That(GuestSheetLines.Tags(Qemu()), Is.EqualTo("Tags : —"));
            });
        }

        void Disks_WhenAWindowsVmHasEfiAndTpm_ShouldListTheOptionsOfEachDisk()
        {
            var line = GuestSheetLines.Disks(Qemu(_Windows), ["scsi0", "efidisk0", "tpmstate0"]);

            Assert.That(line, Is.EqualTo("Disques détail : scsi0 cache=writeback iothread=1 aio=native discard=on ssd=1 ; " +
                                         "efidisk0 efitype=4m pre-enrolled-keys=1 ; tpmstate0 version=v2.0"));
        }

        void Disks_WhenALinuxDiskHasNoOption_ShouldWriteTheDefaults()
        {
            var line = GuestSheetLines.Disks(Qemu(new() { ["scsi0"] = "local-lvm:vm-105-disk-0,size=32G", ["efidisk0"] = "local-lvm:vm-105-disk-1,size=4M" }),
                ["scsi0", "efidisk0"]);

            Assert.That(line, Is.EqualTo("Disques détail : scsi0 cache=none iothread=0 aio=io_uring discard=ignore ssd=0 ; efidisk0 efitype=2m pre-enrolled-keys=0"));
        }

        void Ha_WhenManagedByANodeAffinityRule_ShouldGiveStateRuleAndLimits()
        {
            var rule = new GuestHaRuleFact("ha-rule-1", "node-affinity", "vm:104,vm:105", "pve-node-11:2,pve-node-12:1", 0, false, null);
            var facts = Qemu(ha: new GuestHaFact("started", null, 1, 1), rules: [rule]);

            Assert.That(GuestSheetLines.Ha(facts), Is.EqualTo("HA détail : started, règle ha-rule-1, max_restart 1, max_relocate 1"));
        }

        void Affinity_WhenARuleIsDisabled_ShouldSayIt()
        {
            var rule = new GuestHaRuleFact("separees", "resource-affinity", "ct:200,vm:104", null, null, true, "negative");

            Assert.That(GuestSheetLines.Affinity(Qemu(rules: [rule], sid: "ct:200")), Is.EqualTo(
                "Affinité : resource-affinity \"separees\" (negative : ct:200, vm:104) désactivée"));
        }

        void Cpu_WhenTheTypeCarriesFlags_ShouldKeepTheTypeAndTheLimitOnly()
        {
            var facts = Qemu(new() { ["cpu"] = "cputype=x86-64-v2-AES,flags=+aes", ["cpulimit"] = "2" });

            Assert.That(GuestSheetLines.Cpu(facts), Is.EqualTo("CPU : type x86-64-v2-AES, numa 0, cpulimit 2, cpuunits 100"));
        }

        void Ha_WhenManagedByAGroupWithNoLimitSet_ShouldGiveTheGroupAndTheDefaultLimits()
        {
            var facts = Qemu(ha: new GuestHaFact("stopped", "prod", null, null));

            Assert.That(GuestSheetLines.Ha(facts), Is.EqualTo("HA détail : stopped, groupe prod, max_restart 1, max_relocate 1"));
        }

        void Cpu_WhenAWindowsVmSetsItsCpu_ShouldWriteTypeNumaLimitAndUnits()
        {
            Assert.That(GuestSheetLines.Cpu(Qemu(_Windows)), Is.EqualTo("CPU : type host, numa 1, cpulimit —, cpuunits 200"));
        }

        void Cpu_WhenNothingIsSet_ShouldWriteTheProxmoxDefaults()
        {
            Assert.That(GuestSheetLines.Cpu(Qemu()), Is.EqualTo("CPU : type défaut (kvm64/x86-64-v2-AES), numa 0, cpulimit —, cpuunits 100"));
        }

        void Cpu_WhenAContainer_ShouldHaveNoTypeNorNuma()
        {
            Assert.That(GuestSheetLines.Cpu(Lxc(new() { ["cpulimit"] = "1.5", ["cpu"] = "host", ["numa"] = "1" })), Is.EqualTo("CPU : cpulimit 1.5, cpuunits 100"));
        }

        void Memory_WhenBalloonIsSet_ShouldGiveItsMinimum()
        {
            Assert.That(GuestSheetLines.Memory(Qemu(_Windows)), Is.EqualTo("Mémoire : balloon actif, min 2048 Mio"));
        }

        void Memory_WhenBalloonIsZero_ShouldSayDisabled()
        {
            Assert.That(GuestSheetLines.Memory(Qemu(new() { ["balloon"] = "0", ["memory"] = "8192" })), Is.EqualTo("Mémoire : balloon désactivé"));
        }

        void Memory_WhenBalloonIsAbsent_ShouldSayActiveWithMinEqualToMemory()
        {
            Assert.That(GuestSheetLines.Memory(Qemu(new() { ["memory"] = "8192" })), Is.EqualTo("Mémoire : balloon actif, min = memory"));
        }

        void Disks_WhenNoDisk_ShouldWriteTheDash()
        {
            Assert.That(GuestSheetLines.Disks(Qemu(), []), Is.EqualTo("Disques détail : —"));
        }

        void Ha_WhenManagedWithNeitherGroupNorRule_ShouldWriteTheDash()
        {
            Assert.That(GuestSheetLines.Ha(Qemu(ha: new GuestHaFact("started", null, 3, 2))), Is.EqualTo("HA détail : started, groupe —, max_restart 3, max_relocate 2"));
        }

        void Ha_WhenTheVmIsNotInTheHa_ShouldSayNotManaged()
        {
            Assert.That(GuestSheetLines.Ha(Qemu()), Is.EqualTo("HA détail : non géré"));
        }

        void Ha_WhenTheResourcesCannotBeRead_ShouldSayUnreadableNeverNotManaged()
        {
            Assert.That(GuestSheetLines.Ha(Qemu(haReadable: false)), Is.EqualTo("HA détail : illisible"));
        }

        void Affinity_WhenNoRuleCitesTheVm_ShouldWriteTheDash()
        {
            Assert.That(GuestSheetLines.Affinity(Qemu(rules: [new("x", "node-affinity", "vm:999", "n1", 0, false, null)])), Is.EqualTo("Affinité : —"));
        }

        void Affinity_WhenTheRulesCannotBeRead_ShouldSayUnreadable()
        {
            Assert.That(GuestSheetLines.Affinity(new GuestSheetFacts(false, "vm:104", new Dictionary<string, string>(), null, true, null)), Is.EqualTo("Affinité : illisible"));
        }
    }
}
