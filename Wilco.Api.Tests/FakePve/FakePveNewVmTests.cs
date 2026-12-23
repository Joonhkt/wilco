using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>"New VM…" on the fake Proxmox side: ISOs of the storages and creation of an empty VM (POST /nodes/{node}/qemu without archive), in the real format.</summary>
[TestFixture]
public sealed class FakePveNewVmTests
{
    private const string Node = "pve-node-01";

    private static FakePveState State(int seed = 1) =>
        new(new FakePveOptions { ClusterName = "pve-test", Seed = seed, NodeCount = 3, TaskDuration = TimeSpan.Zero });

    private static Dictionary<string, string> Form(int vmId, string disk = "ceph-vm:50", string iso = "local:iso/debian-12.7.0-amd64-netinst.iso") => new()
    {
        ["vmid"] = vmId.ToString(System.Globalization.CultureInfo.InvariantCulture), ["name"] = "web-01", ["ostype"] = "l26", ["cores"] = "2",
        ["memory"] = "4096", ["scsihw"] = "virtio-scsi-single", ["scsi0"] = disk, ["ide2"] = $"{iso},media=cdrom", ["net0"] = "virtio,bridge=vnet20",
        ["agent"] = "1", ["boot"] = "order=scsi0;ide2"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CreateVm_WhenEmptyVmWithNewDiskAndIso_ShouldAllocateTheDiskAndUnlockAtTheEndOfTheTask", CreateVm_WhenEmptyVmWithNewDiskAndIso_ShouldAllocateTheDiskAndUnlockAtTheEndOfTheTask),
            ("SetConfig_WhenACdIsInsertedThenEjected_ShouldCheckTheIsoLikeProxmox", SetConfig_WhenACdIsInsertedThenEjected_ShouldCheckTheIsoLikeProxmox),
            ("AgentInterfaces_WhenMetzVmCreatedOnAVnetWithoutTag_ShouldGiveAnAddressOfItsVlan", AgentInterfaces_WhenMetzVmCreatedOnAVnetWithoutTag_ShouldGiveAnAddressOfItsVlan),
            ("AddIso_ShouldAppearAtTheEndOfTheTaskAndRefuseADuplicate", AddIso_ShouldAppearAtTheEndOfTheTaskAndRefuseADuplicate),
            ("StorageContent_WhenIsoContent_ShouldListTheIsosInTheRealFormat", StorageContent_WhenIsoContent_ShouldListTheIsosInTheRealFormat),
            ("SdnVnets_WhenMetzCluster_ShouldHaveAVnetPerClientVlanWithoutSubnet", SdnVnets_WhenMetzCluster_ShouldHaveAVnetPerClientVlanWithoutSubnet),
            ("DeleteIso_ShouldRemoveItFromTheStorage", DeleteIso_ShouldRemoveItFromTheStorage),
            ("""CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox ("local:50", "storage 'local' does not support vm images")""", () => CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox("local:50", "storage 'local' does not support vm images")),
            ("""CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox ("absent:50", "storage 'absent' does not exist")""", () => CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox("absent:50", "storage 'absent' does not exist")),
            ("""CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox ("zfs-nvme:50", "storage 'zfs-nvme' is not available on node 'pve-node-01'")""", () => CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox("zfs-nvme:50", "storage 'zfs-nvme' is not available on node 'pve-node-01'")),
            ("""CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox ("local-lvm:5000", "not enough space on storage 'local-lvm'")""", () => CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox("local-lvm:5000", "not enough space on storage 'local-lvm'")),
            ("CreateVm_WhenVmIdIsTaken_ShouldFailLikeProxmox", CreateVm_WhenVmIdIsTaken_ShouldFailLikeProxmox),
            ("CreateVm_WhenTheIsoDoesNotExist_ShouldFailLikeProxmox", CreateVm_WhenTheIsoDoesNotExist_ShouldFailLikeProxmox));

        void CreateVm_WhenEmptyVmWithNewDiskAndIso_ShouldAllocateTheDiskAndUnlockAtTheEndOfTheTask()
        {
            var state = State();

            var upid = state.CreateVm(Node, 120002, Form(120002));
            var guest = state.Guest(Node, "qemu", 120002);
            var config = state.Config(guest);

            Assert.Multiple(() =>
            {
                Assert.That(upid, Does.Contain(":qmcreate:120002:"));
                Assert.That(config["scsi0"], Is.EqualTo("ceph-vm:vm-120002-disk-0,size=50G"));
                Assert.That(config["ide2"], Does.StartWith("local:iso/debian-12.7.0-amd64-netinst.iso,media=cdrom,size="));
                Assert.That(config["net0"], Does.Match("^virtio=BC:24:11:[0-9A-F:]+,bridge=vnet20$"));
                Assert.That(config.ContainsKey("vmid"), Is.False);
                Assert.That(guest.DiskSize, Is.EqualTo(50L << 30));
                Assert.That(state.TaskStatus(Node, upid)["exitstatus"], Is.EqualTo("OK"));
                Assert.That(guest.Lock, Is.Null, "déverrouillée à la fin de la tâche");
                Assert.That(state.Resources().Any(r => r.GetValueOrDefault("vmid") is 120002), Is.True);
            });
        }

        void SetConfig_WhenACdIsInsertedThenEjected_ShouldCheckTheIsoLikeProxmox()
        {
            var state = State();
            state.CreateVm(Node, 120010, Form(120010));
            var guest = state.Guest(Node, "qemu", 120010);

            state.SetConfig(guest, new Dictionary<string, string> { ["scsi1"] = "local:iso/virtio-win-0.1.262.iso,media=cdrom" });
            var inserted = state.Config(guest)["scsi1"];
            state.SetConfig(guest, new Dictionary<string, string> { ["scsi1"] = "none,media=cdrom" });

            Assert.Multiple(() =>
            {
                Assert.That(inserted, Does.StartWith("local:iso/virtio-win-0.1.262.iso,media=cdrom,size="));
                Assert.That(state.Config(guest)["scsi1"], Is.EqualTo("none,media=cdrom"));
                Assert.That(() => state.SetConfig(guest, new Dictionary<string, string> { ["ide2"] = "local:iso/absente.iso,media=cdrom" }),
                    Throws.TypeOf<FakePveException>().With.Message.Contains("does not exist"));
            });
        }

        void AgentInterfaces_WhenMetzVmCreatedOnAVnetWithoutTag_ShouldGiveAnAddressOfItsVlan()
        {
            // Otherwise the VNet no longer has a /24 common to its VMs and disappears from "New VM…" and from the Network report.
            var state = State(FakePveState.MetzSeed);
            var form = Form(23201002);
            form["net0"] = "virtio,bridge=v201";
            form["start"] = "1";
            // Empty drive: a VM still on its install ISO has no agent that answers.
            form["ide2"] = "none,media=cdrom";

            var upid = state.CreateVm(Node, 23201002, form);
            state.TaskStatus(Node, upid);
            var eth0 = ((object[])state.AgentInterfaces(state.Guest(Node, "qemu", 23201002))["result"]!).OfType<Dictionary<string, object?>>()
                .Single(i => Equals(i["name"], "eth0"));
            var ipv4 = ((Dictionary<string, object?>[])eth0["ip-addresses"]!).First(a => Equals(a["ip-address-type"], "ipv4"));

            Assert.That((string)ipv4["ip-address"]!, Does.StartWith("172.23.201."));
        }

        void AddIso_ShouldAppearAtTheEndOfTheTaskAndRefuseADuplicate()
        {
            var state = State();

            var upid = state.AddIso(Node, "local", "iso", "alpine.iso", 60L << 20, false);
            state.TaskStatus(Node, upid);

            Assert.Multiple(() =>
            {
                Assert.That(upid, Does.Contain(":imgcopy:"));
                Assert.That(state.StorageContent(Node, "local", "iso", null).Select(i => (string)i["volid"]!), Does.Contain("local:iso/alpine.iso"));
                Assert.That(() => state.AddIso(Node, "local", "iso", "alpine.iso", 1, true), Throws.TypeOf<FakePveException>().With.Message.Contains("existing"));
                Assert.That(() => state.AddIso(Node, "ceph-vm", "iso", "b.iso", 1, true), Throws.TypeOf<FakePveException>(), "stockage sans ISO");
            });
        }

        void StorageContent_WhenIsoContent_ShouldListTheIsosInTheRealFormat()
        {
            var isos = State().StorageContent(Node, "local", "iso", null);

            Assert.Multiple(() =>
            {
                Assert.That(isos.Select(i => (string)i["volid"]!), Does.Contain("local:iso/debian-12.7.0-amd64-netinst.iso")
                    .And.Contain("local:iso/virtio-win-0.1.262.iso").And.Contain("local:iso/fr-fr_windows_server_2022.iso"));
                Assert.That(isos.All(i => i["format"] is "iso" && i["size"] is long && i["ctime"] is long), Is.True, "volid, format, taille et date");
                Assert.That(State().StorageContent(Node, "ceph-vm", "iso", null), Is.Empty);
            });
        }

        void SdnVnets_WhenMetzCluster_ShouldHaveAVnetPerClientVlanWithoutSubnet()
        {
            var state = State(FakePveState.MetzSeed);

            var vnets = state.SdnVnets().Select(v => (Name: (string)v["vnet"]!, Tag: (int)v["tag"]!)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(vnets, Does.Contain(("v200", 200)).And.Contain(("v205", 205)).And.Contain(("vnet20", 20)).And.Contain(("vnet30", 30)));
                Assert.That(state.SdnSubnets("v200"), Is.Empty, "comme les VNets réels : sans sous-réseau");
                Assert.That(state.SdnSubnets("vnet30").Single()["cidr"], Is.EqualTo("172.23.30.0/24"));
            });
        }

        void DeleteIso_ShouldRemoveItFromTheStorage()
        {
            var state = State();

            state.DeleteIso(Node, "local", "local:iso/debian-12.7.0-amd64-netinst.iso");

            Assert.Multiple(() =>
            {
                Assert.That(state.StorageContent(Node, "local", "iso", null).Select(i => (string)i["volid"]!),
                    Does.Not.Contain("local:iso/debian-12.7.0-amd64-netinst.iso"));
                Assert.That(() => state.DeleteIso(Node, "local", "local:iso/absente.iso"), Throws.TypeOf<FakePveException>());
            });
        }

        void CreateVm_WhenTheDiskStorageDoesNotFit_ShouldFailLikeProxmox(string disk, string message)
        {
            var state = State();

            var error = Assert.Throws<FakePveException>(() => state.CreateVm(Node, 120003, Form(120003, disk)));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Message, Does.Contain(message));
                Assert.That(() => state.Guest(Node, "qemu", 120003), Throws.TypeOf<FakePveException>(), "rien n'est créé");
            });
        }

        void CreateVm_WhenVmIdIsTaken_ShouldFailLikeProxmox()
        {
            var error = Assert.Throws<FakePveException>(() => State().CreateVm(Node, 100, Form(100)));

            Assert.That(error!.Message, Does.Contain("VM 100 already exists"));
        }

        void CreateVm_WhenTheIsoDoesNotExist_ShouldFailLikeProxmox()
        {
            var error = Assert.Throws<FakePveException>(() => State().CreateVm(Node, 120004, Form(120004, iso: "local:iso/absent.iso")));

            Assert.That(error!.Message, Is.EqualTo("volume 'local:iso/absent.iso' does not exist"));
        }
    }
}
