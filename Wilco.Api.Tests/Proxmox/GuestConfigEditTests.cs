using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class GuestConfigEditTests
{
    private static readonly Dictionary<string, string> _Qemu = new()
    {
        ["name"] = "ges-psql",
        ["sockets"] = "1",
        ["cores"] = "4",
        ["memory"] = "8192",
        ["scsi0"] = "ceph-vm:vm-100-disk-0,iothread=1,size=100G",
        ["ide2"] = "local:iso/debian.iso,media=cdrom,size=754M",
        ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,tag=20",
        ["net1"] = "virtio=BC:24:11:00:00:02,bridge=vmbr1"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GuestConfig_WhenValuesOutOfRange_ShouldReturnError", GuestConfig_WhenValuesOutOfRange_ShouldReturnError),
            ("PlanConfigChanges_WhenNetworkUnchanged_ShouldSkipIt", PlanConfigChanges_WhenNetworkUnchanged_ShouldSkipIt),
            ("PlanConfigChanges_WhenOnlyMemoryChanges_ShouldSendOnlyMemory", PlanConfigChanges_WhenOnlyMemoryChanges_ShouldSendOnlyMemory),
            ("PlanConfigChanges_WhenRenamed_ShouldSendTheNameOrTheHostname", PlanConfigChanges_WhenRenamed_ShouldSendTheNameOrTheHostname),
            ("PlanConfigChanges_WhenResizingDataDisk_ShouldPlanResize", PlanConfigChanges_WhenResizingDataDisk_ShouldPlanResize),
            ("""PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox ("2048", 4096, false)""", () => PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox("2048", 4096, false)),
            ("""PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox ("0", 1024, false)""", () => PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox("0", 1024, false)),
            ("""PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox ("4096", 4096, false)""", () => PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox("4096", 4096, false)),
            ("""PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox ("4096", 2048, true)""", () => PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox("4096", 2048, true)),
            ("PlanConfigChanges_WhenTheSameDiskIsListedTwice_ShouldRefuseRatherThanGrowItTwice", PlanConfigChanges_WhenTheSameDiskIsListedTwice_ShouldRefuseRatherThanGrowItTwice),
            ("PlanConfigChanges_WhenMemoryHasTheNamedForm_ShouldKeepTheHotplugMaximum", PlanConfigChanges_WhenMemoryHasTheNamedForm_ShouldKeepTheHotplugMaximum),
            ("PlanConfigChanges_WhenAContainerWithoutCoresGetsALimit_ShouldWriteIt", PlanConfigChanges_WhenAContainerWithoutCoresGetsALimit_ShouldWriteIt),
            ("WithBridgeAndVlan_WhenChangingBoth_ShouldKeepModelMacAndOptionsInPlace", WithBridgeAndVlan_WhenChangingBoth_ShouldKeepModelMacAndOptionsInPlace),
            ("WithBridgeAndVlan_WhenVlanRemoved_ShouldDropTag", WithBridgeAndVlan_WhenVlanRemoved_ShouldDropTag),
            ("WithBridgeAndVlan_WhenContainerWithoutTag_ShouldAppendTag", WithBridgeAndVlan_WhenContainerWithoutTag_ShouldAppendTag),
            ("PlanConfigChanges_WhenResizingCdrom_ShouldRefuse", PlanConfigChanges_WhenResizingCdrom_ShouldRefuse),
            ("PlanConfigChanges_WhenUnknownNetwork_ShouldRefuse", PlanConfigChanges_WhenUnknownNetwork_ShouldRefuse),
            ("PlanConfigChanges_WhenSocketsOnContainer_ShouldRefuse", PlanConfigChanges_WhenSocketsOnContainer_ShouldRefuse),
            ("PlanConfigChanges_WhenCpuTypeAndDynamicRam_ShouldWriteThemWithTheRest", PlanConfigChanges_WhenCpuTypeAndDynamicRam_ShouldWriteThemWithTheRest),
            ("PlanConfigChanges_WhenLimitAndWeights_ShouldWriteOnlyWhatDiffers", PlanConfigChanges_WhenLimitAndWeights_ShouldWriteOnlyWhatDiffers),
            ("Hotplug_WhenOptions_ShouldTellWhatAppliesLive (false, null, false, false, false)", () => Hotplug_WhenOptions_ShouldTellWhatAppliesLive(false, null, false, false, false)),
            ("""Hotplug_WhenOptions_ShouldTellWhatAppliesLive (false, "network,disk,cpu", false, false, false)""", () => Hotplug_WhenOptions_ShouldTellWhatAppliesLive(false, "network,disk,cpu", false, false, false)),
            ("""Hotplug_WhenOptions_ShouldTellWhatAppliesLive (false, "network,disk,cpu,memory", false, false, false)""", () => Hotplug_WhenOptions_ShouldTellWhatAppliesLive(false, "network,disk,cpu,memory", false, false, false)),
            ("""Hotplug_WhenOptions_ShouldTellWhatAppliesLive (false, "network,disk,cpu,memory", true, false, true)""", () => Hotplug_WhenOptions_ShouldTellWhatAppliesLive(false, "network,disk,cpu,memory", true, false, true)),
            ("Hotplug_WhenOptions_ShouldTellWhatAppliesLive (true, null, false, true, true)", () => Hotplug_WhenOptions_ShouldTellWhatAppliesLive(true, null, false, true, true)),
            ("DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive (null, true)", () => DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive(null, true)),
            ("""DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive ("1", true)""", () => DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive("1", true)),
            ("""DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive ("network,disk,usb", true)""", () => DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive("network,disk,usb", true)),
            ("""DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive ("0", false)""", () => DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive("0", false)),
            ("""DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive ("network,usb", false)""", () => DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive("network,usb", false)),
            ("""WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount (null, 2048, "2048")""", () => WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount(null, 2048, "2048")),
            ("""WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount ("4096", 2048, "2048")""", () => WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount("4096", 2048, "2048")),
            ("""WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount ("current=4096", 2048, "current=2048")""", () => WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount("current=4096", 2048, "current=2048")),
            ("""WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount ("max=65536", 2048, "current=2048,max=65536")""", () => WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount("max=65536", 2048, "current=2048,max=65536")));

        void PlanConfigChanges_WhenCpuTypeAndDynamicRam_ShouldWriteThemWithTheRest()
        {
            var raw = new Dictionary<string, string>(_Qemu) { ["cpu"] = "x86-64-v2-AES,flags=+aes", ["balloon"] = "4096" };
            (Dictionary<string, string?> Form, IReadOnlyList<string> Changes, IReadOnlyList<DiskResize>) Plan(GuestConfigUpdateRequest request, GuestType type = GuestType.Qemu) =>
                GuestOperationsService.PlanConfigChanges(type, raw, request);

            var plan = Plan(new GuestConfigUpdateRequest { Cores = 2, CpuType = "host", MemoryMb = 2048, BalloonMb = 1024 });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Form, Is.EqualTo(new Dictionary<string, string?> { ["cores"] = "2", ["cpu"] = "host,flags=+aes", ["memory"] = "2048", ["balloon"] = "1024" }), "one write, the other CPU options kept");
                Assert.That(Plan(new GuestConfigUpdateRequest { BalloonMb = 0 }).Form, Is.EqualTo(new Dictionary<string, string?> { ["balloon"] = "0" }), "dynamic RAM off");
                Assert.That(Plan(new GuestConfigUpdateRequest { CpuType = "x86-64-v2-AES", BalloonMb = 4096 }).Form, Is.Empty, "nothing changes");
                Assert.Throws<ApiException>(() => Plan(new GuestConfigUpdateRequest { BalloonMb = 16384 }), "a minimum above the RAM");
                Assert.Throws<ApiException>(() => Plan(new GuestConfigUpdateRequest { MemoryMb = 2048 }), "a RAM below the minimum left as it is");
                Assert.Throws<ApiException>(() => Plan(new GuestConfigUpdateRequest { CpuType = "host" }, GuestType.Lxc));
                Assert.Throws<ApiException>(() => Plan(new GuestConfigUpdateRequest { BalloonMb = 1024 }, GuestType.Lxc));
            });
        }

        void PlanConfigChanges_WhenLimitAndWeights_ShouldWriteOnlyWhatDiffers()
        {
            Dictionary<string, string?> Form(GuestConfigUpdateRequest request, GuestType type = GuestType.Qemu) => GuestOperationsService.PlanConfigChanges(type, _Qemu, request).Form;

            Assert.Multiple(() =>
            {
                Assert.That(Form(new GuestConfigUpdateRequest { CpuLimit = 1.5, CpuUnits = 200, MemoryShares = 0 }),
                    Is.EqualTo(new Dictionary<string, string?> { ["cpulimit"] = "1.5", ["cpuunits"] = "200", ["shares"] = "0" }));
                Assert.That(Form(new GuestConfigUpdateRequest { CpuLimit = 0, CpuUnits = 100, MemoryShares = 1000 }), Is.Empty, "the Proxmox defaults are not written");
                Assert.That(GuestOperationsService.PlanConfigChanges(GuestType.Lxc, new Dictionary<string, string> { ["cores"] = "2", ["cpulimit"] = "0.5" }, new GuestConfigUpdateRequest { CpuLimit = 0 }).Form,
                    Is.EqualTo(new Dictionary<string, string?> { ["delete"] = "cpulimit" }), "no limit: a running container refuses 0");
                Assert.Throws<ApiException>(() => Form(new GuestConfigUpdateRequest { MemoryShares = 500 }, GuestType.Lxc), "a container has no dynamic RAM");
            });
        }

        void GuestConfig_WhenValuesOutOfRange_ShouldReturnError()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { Sockets = 5 }), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { MemoryMb = 64 }), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { CpuLimit = double.NaN }), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { CpuUnits = 0 }), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { MemoryShares = 50001 }), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest
                {
                    Networks = [new NetworkUpdate { Key = "net0", Bridge = "vmbr0", VlanTag = 4095 }]
                }), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest
                {
                    Networks = [new NetworkUpdate { Key = "net0", Bridge = "vmbr0;rm" }]
                }), Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 0 }] }),
                    Is.Not.Null);
                Assert.That(ProxmoxValidator.GuestConfig(new GuestConfigUpdateRequest { Cores = 8, MemoryMb = 16384 }), Is.Null);
            });
        }

        void PlanConfigChanges_WhenNetworkUnchanged_ShouldSkipIt()
        {
            var plan = GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu, new GuestConfigUpdateRequest
            {
                Networks = [new NetworkUpdate { Key = "net0", Bridge = "vmbr0", VlanTag = 20 }, new NetworkUpdate { Key = "net1", Bridge = "vmbr1", VlanTag = 40 }]
            });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Form.Keys, Is.EqualTo(new[] { "net1" }));
                Assert.That(plan.Form["net1"], Is.EqualTo("virtio=BC:24:11:00:00:02,bridge=vmbr1,tag=40"));
                Assert.That(plan.Changes, Is.EqualTo(new[] { "net1 vmbr1/- → vmbr1/40" }));
            });
        }

        void PlanConfigChanges_WhenOnlyMemoryChanges_ShouldSendOnlyMemory()
        {
            var plan = GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu,
                new GuestConfigUpdateRequest { Sockets = 1, Cores = 4, MemoryMb = 12288 });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Form, Is.EqualTo(new Dictionary<string, string?> { ["memory"] = "12288" }));
                Assert.That(plan.Changes, Is.EqualTo(new[] { "memory 8192 → 12288" }));
                Assert.That(plan.Resizes, Is.Empty);
            });
        }

        void PlanConfigChanges_WhenRenamed_ShouldSendTheNameOrTheHostname()
        {
            var vm = GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu, new GuestConfigUpdateRequest { Name = "ges-psql2" });
            var same = GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu, new GuestConfigUpdateRequest { Name = "ges-psql" });
            Assert.Multiple(() =>
            {
                Assert.That(vm.Form, Is.EqualTo(new Dictionary<string, string?> { ["name"] = "ges-psql2" }));
                Assert.That(vm.Changes, Is.EqualTo(new[] { "name ges-psql → ges-psql2" }));
                Assert.That(same.Form, Is.Empty, "même nom : rien à changer");
            });
        }

        void PlanConfigChanges_WhenResizingDataDisk_ShouldPlanResize()
        {
            var plan = GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu,
                new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 20 }] });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Form, Is.Empty);
                Assert.That(plan.Resizes.Single().Disk, Is.EqualTo("scsi0"));
            });
        }

        void PlanConfigChanges_WhenMemoryGoesBelowTheBalloonMinimum_ShouldRefuseBeforeProxmox(string balloon, long memoryMb, bool refused)
        {
            var raw = new Dictionary<string, string>(_Qemu) { ["balloon"] = balloon };
            var request = new GuestConfigUpdateRequest { MemoryMb = memoryMb };

            if (refused)
                Assert.Throws<ApiException>(() => GuestOperationsService.PlanConfigChanges(GuestType.Qemu, raw, request));
            else
                Assert.DoesNotThrow(() => GuestOperationsService.PlanConfigChanges(GuestType.Qemu, raw, request));
        }

        void PlanConfigChanges_WhenTheSameDiskIsListedTwice_ShouldRefuseRatherThanGrowItTwice()
        {
            var request = new GuestConfigUpdateRequest
            {
                DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 10 }, new DiskResize { Disk = "scsi0", AddGb = 10 }]
            };

            Assert.Throws<ApiException>(() => GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu, request));
        }

        void PlanConfigChanges_WhenMemoryHasTheNamedForm_ShouldKeepTheHotplugMaximum()
        {
            var raw = new Dictionary<string, string>(_Qemu) { ["memory"] = "current=8192,max=65536" };

            var plan = GuestOperationsService.PlanConfigChanges(GuestType.Qemu, raw, new GuestConfigUpdateRequest { MemoryMb = 12288 });

            Assert.That(plan.Form, Is.EqualTo(new Dictionary<string, string?> { ["memory"] = "current=12288,max=65536" }));
        }

        void PlanConfigChanges_WhenAContainerWithoutCoresGetsALimit_ShouldWriteIt()
        {
            var lxc = new Dictionary<string, string> { ["hostname"] = "ct", ["memory"] = "1024" };

            var plan = GuestOperationsService.PlanConfigChanges(GuestType.Lxc, lxc, new GuestConfigUpdateRequest { Cores = 1 });

            Assert.That(plan.Form, Is.EqualTo(new Dictionary<string, string?> { ["cores"] = "1" }), "sans limite → 1 cœur : à écrire, pas « rien à changer »");
        }

        void WithBridgeAndVlan_WhenChangingBoth_ShouldKeepModelMacAndOptionsInPlace()
        {
            var value = GuestConfigEdit.WithBridgeAndVlan("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,tag=20", "vmbr1", 30);

            Assert.That(value, Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr1,firewall=1,tag=30"));
        }

        void WithBridgeAndVlan_WhenVlanRemoved_ShouldDropTag()
        {
            var value = GuestConfigEdit.WithBridgeAndVlan("virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20,firewall=1", "vmbr0", null);

            Assert.That(value, Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1"));
        }

        void WithBridgeAndVlan_WhenContainerWithoutTag_ShouldAppendTag()
        {
            var value = GuestConfigEdit.WithBridgeAndVlan("name=eth0,bridge=vmbr0,ip=dhcp", "vmbr0", 12);

            Assert.That(value, Is.EqualTo("name=eth0,bridge=vmbr0,ip=dhcp,tag=12"));
        }

        void PlanConfigChanges_WhenResizingCdrom_ShouldRefuse()
        {
            var request = new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "ide2", AddGb = 10 }] };

            Assert.Throws<ApiException>(() => GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu, request));
        }

        void PlanConfigChanges_WhenUnknownNetwork_ShouldRefuse()
        {
            var request = new GuestConfigUpdateRequest { Networks = [new NetworkUpdate { Key = "net5", Bridge = "vmbr0" }] };

            Assert.Throws<ApiException>(() => GuestOperationsService.PlanConfigChanges(GuestType.Qemu, _Qemu, request));
        }

        void PlanConfigChanges_WhenSocketsOnContainer_ShouldRefuse()
        {
            var lxc = new Dictionary<string, string> { ["hostname"] = "ct", ["cores"] = "2", ["memory"] = "1024" };

            Assert.Throws<ApiException>(() => GuestOperationsService.PlanConfigChanges(GuestType.Lxc, lxc, new GuestConfigUpdateRequest { Sockets = 2 }));
        }

        void Hotplug_WhenOptions_ShouldTellWhatAppliesLive(bool container, string? hotplug, bool numa, bool cpu, bool memory)
        {
            Assert.That(GuestConfigEdit.Hotplug(container, hotplug, numa), Is.EqualTo((cpu, memory)));
        }

        void DiskHotplug_WhenHotplugOption_ShouldTellWhetherANewDiskIsPluggedLive(string? hotplug, bool expected)
        {
            Assert.That(GuestConfigEdit.DiskHotplug(hotplug), Is.EqualTo(expected));
        }

        void WithMemory_WhenCurrentValue_ShouldReplaceOnlyTheAmount(string? current, long memoryMb, string expected)
        {
            Assert.That(GuestConfigEdit.WithMemory(current, memoryMb), Is.EqualTo(expected));
        }
    }
}

[TestFixture]
public sealed class HaStatusParserTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Summarize_WhenClusterWithHa_ShouldCountAndReadQuorumMasterAndLrm", Summarize_WhenClusterWithHa_ShouldCountAndReadQuorumMasterAndLrm),
            ("Summarize_WhenNoResource_ShouldBeDisabledButKeepQuorum", Summarize_WhenNoResource_ShouldBeDisabledButKeepQuorum),
            ("""State_WhenLrmStatus_ShouldExtractState ("pve1 (active, Thu Oct  2 10:00:00 2026)", "active")""", () => State_WhenLrmStatus_ShouldExtractState("pve1 (active, Thu Oct  2 10:00:00 2026)", "active")),
            ("""State_WhenLrmStatus_ShouldExtractState ("pve2 (idle, Thu Oct  2 10:00:00 2026)", "idle")""", () => State_WhenLrmStatus_ShouldExtractState("pve2 (idle, Thu Oct  2 10:00:00 2026)", "idle")),
            ("""State_WhenLrmStatus_ShouldExtractState ("pve3 (maintenance mode, Thu Oct  2 10:00:00 2026)", "maintenance")""", () => State_WhenLrmStatus_ShouldExtractState("pve3 (maintenance mode, Thu Oct  2 10:00:00 2026)", "maintenance")),
            ("""State_WhenLrmStatus_ShouldExtractState ("wait_for_agent_lock", "wait_for_agent_lock")""", () => State_WhenLrmStatus_ShouldExtractState("wait_for_agent_lock", "wait_for_agent_lock")),
            ("""State_WhenLrmStatus_ShouldExtractState (null, "unknown")""", () => State_WhenLrmStatus_ShouldExtractState(null, "unknown")));

        void Summarize_WhenClusterWithHa_ShouldCountAndReadQuorumMasterAndLrm()
        {
            IReadOnlyList<PveHaStatusItem> status =
            [
                new() { Id = "quorum", Type = "quorum", Status = "OK", Quorate = 1 },
                new() { Id = "master", Type = "master", Node = "pve1", Status = "pve1 (active, Thu Oct  2 10:00:00 2026)" },
                new() { Id = "lrm:pve1", Type = "lrm", Node = "pve1", Status = "pve1 (active, Thu Oct  2 10:00:00 2026)" },
                new() { Id = "lrm:pve2", Type = "lrm", Node = "pve2", Status = "pve2 (idle, Thu Oct  2 10:00:00 2026)" }
            ];
            IReadOnlyList<HaResourceDto> resources =
            [
                new() { Sid = "vm:100", State = "started", CrmState = "started", Group = "prod" },
                new() { Sid = "vm:101", State = "stopped", CrmState = "stopped", Group = "prod" },
                new() { Sid = "vm:102", State = "started", CrmState = "error", Group = "dmz" }
            ];

            var summary = HaStatusParser.Summarize(status, resources);

            Assert.Multiple(() =>
            {
                Assert.That(summary.Enabled, Is.True);
                Assert.That(summary.Quorate, Is.True);
                Assert.That(summary.MasterNode, Is.EqualTo("pve1"));
                Assert.That(summary.Lrm, Is.EqualTo(new Dictionary<string, string> { ["pve1"] = "active", ["pve2"] = "idle" }));
                Assert.That((summary.Started, summary.Stopped, summary.Error), Is.EqualTo((1, 1, 1)));
                Assert.That(summary.Groups, Is.EqualTo(new[] { "dmz", "prod" }));
            });
        }

        void Summarize_WhenNoResource_ShouldBeDisabledButKeepQuorum()
        {
            var summary = HaStatusParser.Summarize([new PveHaStatusItem { Type = "quorum", Status = "OK", Quorate = 1 }], []);

            Assert.Multiple(() =>
            {
                Assert.That(summary.Enabled, Is.False);
                Assert.That(summary.Quorate, Is.True);
            });
        }

        void State_WhenLrmStatus_ShouldExtractState(string? status, string expected)
        {
            Assert.That(HaStatusParser.State(status), Is.EqualTo(expected));
        }
    }
}

[TestFixture]
public sealed class GuestIpParserTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AddressesFromAgent_WhenSeveralInterfaces_ShouldKeepTheInterfaceOfEachAddress", AddressesFromAgent_WhenSeveralInterfaces_ShouldKeepTheInterfaceOfEachAddress),
            ("AddressesFromAgent_WhenContainerBridgesArePresent_ShouldNotListThemAsTheVmAddresses", AddressesFromAgent_WhenContainerBridgesArePresent_ShouldNotListThemAsTheVmAddresses),
            ("AddressesFromLxc_WhenInterfacesOfProxmox9_ShouldReadInetAndItsInterface", AddressesFromLxc_WhenInterfacesOfProxmox9_ShouldReadInetAndItsInterface),
            ("FromAgent_WhenWindowsAgentOfProxmox9_ShouldKeepOnlyTheRoutableAddress", FromAgent_WhenWindowsAgentOfProxmox9_ShouldKeepOnlyTheRoutableAddress),
            ("FromAgent_WhenLoopbackAndLinkLocal_ShouldKeepRoutableIpv4First", FromAgent_WhenLoopbackAndLinkLocal_ShouldKeepRoutableIpv4First),
            ("FromLxc_WhenInetWithPrefix_ShouldStripPrefix", FromLxc_WhenInetWithPrefix_ShouldStripPrefix),
            ("FromAgent_WhenAnEntryHasAnUnexpectedShape_ShouldSkipItInsteadOfFailing", FromAgent_WhenAnEntryHasAnUnexpectedShape_ShouldSkipItInsteadOfFailing),
            ("FromConfig_WhenDhcp_ShouldIgnoreIt", FromConfig_WhenDhcp_ShouldIgnoreIt));

        void AddressesFromAgent_WhenSeveralInterfaces_ShouldKeepTheInterfaceOfEachAddress()
        {
            using var json = System.Text.Json.JsonDocument.Parse("""
                { "result": [
                  { "name": "lo", "ip-addresses": [ { "ip-address": "127.0.0.1" } ] },
                  { "name": "ens18", "ip-addresses": [ { "ip-address": "172.21.20.51" }, { "ip-address": "203.0.113.10" } ] },
                  { "name": "ens19", "ip-addresses": [ { "ip-address": "192.168.5.2" }, { "ip-address": "172.21.20.51" } ] }
                ] }
                """);

            Assert.That(GuestIpParser.AddressesFromAgent(json.RootElement), Is.EqualTo(new[]
            {
                new global::Entities.Models.GuestIpAddress("172.21.20.51", "ens18"), new global::Entities.Models.GuestIpAddress("203.0.113.10", "ens18"),
                new global::Entities.Models.GuestIpAddress("192.168.5.2", "ens19")
            }));
        }

        void AddressesFromAgent_WhenContainerBridgesArePresent_ShouldNotListThemAsTheVmAddresses()
        {
            using var json = System.Text.Json.JsonDocument.Parse("""
                { "result": [
                  { "name": "ens18", "ip-addresses": [ { "ip-address": "192.0.2.217" } ] },
                  { "name": "docker0", "ip-addresses": [ { "ip-address": "172.17.0.1" } ] },
                  { "name": "br-f350be1fdb12", "ip-addresses": [ { "ip-address": "172.18.0.1" } ] },
                  { "name": "veth1a2b3c", "ip-addresses": [ { "ip-address": "fe80::1" } ] }
                ] }
                """);

            Assert.That(GuestIpParser.AddressesFromAgent(json.RootElement), Is.EqualTo(new[] { new global::Entities.Models.GuestIpAddress("192.0.2.217", "ens18") }));
        }

        void AddressesFromLxc_WhenInterfacesOfProxmox9_ShouldReadInetAndItsInterface()
        {
            // Real answer from Proxmox VE 9.2: "ip-addresses" (prefix as text) in addition to inet / inet6.
            using var json = System.Text.Json.JsonDocument.Parse("""
                [{"hardware-address":"00:00:00:00:00:00","inet":"127.0.0.1/8","ip-addresses":[{"ip-address-type":"inet","ip-address":"127.0.0.1","prefix":"8"}],
                  "hwaddr":"00:00:00:00:00:00","inet6":"::1/128","name":"lo"},
                 {"name":"eth0","inet6":"fe80::be24:11ff:fea8:6849/64","hwaddr":"bc:24:11:a8:68:49","inet":"172.21.9.230/24","ip-addresses":[
                  {"ip-address-type":"inet","ip-address":"172.21.9.230","prefix":"24"},{"prefix":"64","ip-address":"fe80::be24:11ff:fea8:6849","ip-address-type":"inet6"}],
                  "hardware-address":"bc:24:11:a8:68:49"}]
                """);

            Assert.That(GuestIpParser.AddressesFromLxc(json.RootElement), Is.EqualTo(new[] { new global::Entities.Models.GuestIpAddress("172.21.9.230", "eth0") }));
        }

        void FromAgent_WhenWindowsAgentOfProxmox9_ShouldKeepOnlyTheRoutableAddress()
        {
            // Answer from Proxmox 9 (Windows Server): link-local with zone index "%5", loopback "Loopback Pseudo-Interface 1".
            using var json = System.Text.Json.JsonDocument.Parse("""
                {"result":[{"hardware-address":"bc:24:11:80:dc:0a","name":"Ethernet","ip-addresses":[{"ip-address-type":"ipv6","prefix":64,
                  "ip-address":"fe80::2cf:5bc5:a472:26dd%5"},{"ip-address":"172.21.9.216","prefix":24,"ip-address-type":"ipv4"}]},
                 {"ip-addresses":[{"ip-address":"::1","prefix":128,"ip-address-type":"ipv6"},{"ip-address-type":"ipv4","prefix":8,"ip-address":"127.0.0.1"}],
                  "name":"Loopback Pseudo-Interface 1"}]}
                """);

            Assert.That(GuestIpParser.AddressesFromAgent(json.RootElement), Is.EqualTo(new[] { new global::Entities.Models.GuestIpAddress("172.21.9.216", "Ethernet") }));
        }

        void FromAgent_WhenLoopbackAndLinkLocal_ShouldKeepRoutableIpv4First()
        {
            using var json = System.Text.Json.JsonDocument.Parse("""
                { "result": [
                  { "name": "lo", "ip-addresses": [ { "ip-address": "127.0.0.1" }, { "ip-address": "::1" } ] },
                  { "name": "eth0", "ip-addresses": [ { "ip-address": "fe80::1" }, { "ip-address": "2001:db8::5" }, { "ip-address": "172.21.20.51" } ] }
                ] }
                """);

            Assert.That(GuestIpParser.FromAgent(json.RootElement), Is.EqualTo(new[] { "172.21.20.51", "2001:db8::5" }));
        }

        void FromLxc_WhenInetWithPrefix_ShouldStripPrefix()
        {
            using var json = System.Text.Json.JsonDocument.Parse("""
                [ { "name": "lo", "inet": "127.0.0.1/8" }, { "name": "eth0", "inet": "10.0.0.5/24", "inet6": "fe80::2/64" } ]
                """);

            Assert.That(GuestIpParser.FromLxc(json.RootElement), Is.EqualTo(new[] { "10.0.0.5" }));
        }

        void FromAgent_WhenAnEntryHasAnUnexpectedShape_ShouldSkipItInsteadOfFailing()
        {
            using var json = System.Text.Json.JsonDocument.Parse("""
                {"result":[null,{"name":"eth0","ip-addresses":[null,{"ip-address":null},{"ip-address":5},{"ip-address":"172.21.9.215"}]}]}
                """);

            Assert.That(GuestIpParser.FromAgent(json.RootElement), Is.EqualTo(new[] { "172.21.9.215" }));
        }

        void FromConfig_WhenDhcp_ShouldIgnoreIt()
        {
            Assert.That(GuestIpParser.FromConfig(["dhcp", "10.0.120.50/24", null]), Is.EqualTo(new[] { "10.0.120.50" }));
        }
    }

    [Test]
    public void CarteSansPontNEstPasEnvoyeeSiInchangee()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestConfigEdit.SameBridgeAndVlan(null, null, "", null), Is.True, "pont absent lu, champ vide : inchangé");
            Assert.That(GuestConfigEdit.SameBridgeAndVlan("vmbr0", 20, "vmbr0", 20), Is.True);
            Assert.That(GuestConfigEdit.SameBridgeAndVlan(null, null, "vmbr0", null), Is.False);
            Assert.That(GuestConfigEdit.SameBridgeAndVlan("vmbr0", 20, "vmbr0", null), Is.False);
        });
    }
}
