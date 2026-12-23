using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class GuestConfigParserTests
{
    private static readonly Dictionary<string, string> _Qemu = new()
    {
        ["name"] = "dev-sql-01",
        ["cores"] = "4",
        ["sockets"] = "2",
        ["memory"] = "8192",
        ["ostype"] = "l26",
        ["onboot"] = "1",
        ["agent"] = "1,fstrim_cloned_disks=1",
        ["tags"] = "prod;app",
        ["scsi0"] = "ceph-vm:vm-100-disk-0,iothread=1,size=100G",
        ["efidisk0"] = "ceph-vm:vm-100-disk-1,efitype=4m,size=4M",
        ["ide2"] = "local:iso/debian.iso,media=cdrom,size=754M",
        ["ide0"] = "ceph-vm:vm-100-cloudinit,media=cdrom",
        ["unused0"] = "local-lvm:vm-100-disk-9",
        ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,tag=20"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenQemu_ShouldClassifyDisks", Parse_WhenQemu_ShouldClassifyDisks),
            ("Parse_WhenLxc_ShouldUseHostnameRootfsAndIp", Parse_WhenLxc_ShouldUseHostnameRootfsAndIp),
            ("Parse_WhenQemu_ShouldReadCpuMemoryAndFlags", Parse_WhenQemu_ShouldReadCpuMemoryAndFlags),
            ("Parse_WhenACardIsUnplugged_ShouldFlagItWithoutLosingItsOptions", Parse_WhenACardIsUnplugged_ShouldFlagItWithoutLosingItsOptions),
            ("Parse_WhenQemuNetwork_ShouldReadModelMacBridgeVlan", Parse_WhenQemuNetwork_ShouldReadModelMacBridgeVlan),
            ("""Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch ("1", true)""", () => Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch("1", true)),
            ("""Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch ("enabled=1,fstrim_cloned_disks=1", true)""", () => Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch("enabled=1,fstrim_cloned_disks=1", true)),
            ("""Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch ("fstrim_cloned_disks=1,enabled=1", true)""", () => Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch("fstrim_cloned_disks=1,enabled=1", true)),
            ("""Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch ("type=virtio,enabled=1", true)""", () => Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch("type=virtio,enabled=1", true)),
            ("""Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch ("0,fstrim_cloned_disks=1", false)""", () => Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch("0,fstrim_cloned_disks=1", false)),
            ("""Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch ("type=isa", false)""", () => Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch("type=isa", false)),
            ("""Parse_WhenMemoryIsAPropertyString_ShouldReadTheCurrentAmount ("2048", 2048)""", () => Parse_WhenMemoryIsAPropertyString_ShouldReadTheCurrentAmount("2048", 2048)),
            ("""Parse_WhenMemoryIsAPropertyString_ShouldReadTheCurrentAmount ("current=4096", 4096)""", () => Parse_WhenMemoryIsAPropertyString_ShouldReadTheCurrentAmount("current=4096", 4096)),
            ("""Parse_WhenMemoryIsAPropertyString_ShouldReadTheCurrentAmount ("current=1024,max=8192", 1024)""", () => Parse_WhenMemoryIsAPropertyString_ShouldReadTheCurrentAmount("current=1024,max=8192", 1024)),
            ("Parse_WhenVcpusIsSet_ShouldReadTheActiveVcpus", Parse_WhenVcpusIsSet_ShouldReadTheActiveVcpus),
            ("Parse_WhenCoresAreAbsent_ShouldReadTheProxmoxDefault (GuestType.Qemu, 1)", () => Parse_WhenCoresAreAbsent_ShouldReadTheProxmoxDefault(GuestType.Qemu, 1)),
            ("Parse_WhenCoresAreAbsent_ShouldReadTheProxmoxDefault (GuestType.Lxc, 0)", () => Parse_WhenCoresAreAbsent_ShouldReadTheProxmoxDefault(GuestType.Lxc, 0)),
            ("Parse_WhenMemoryIsAbsent_ShouldReadTheProxmoxDefault (GuestType.Qemu)", () => Parse_WhenMemoryIsAbsent_ShouldReadTheProxmoxDefault(GuestType.Qemu)),
            ("Parse_WhenMemoryIsAbsent_ShouldReadTheProxmoxDefault (GuestType.Lxc)", () => Parse_WhenMemoryIsAbsent_ShouldReadTheProxmoxDefault(GuestType.Lxc)),
            ("""ParseSize_ShouldConvertProxmoxUnits ("32G", 32L << 30)""", () => ParseSize_ShouldConvertProxmoxUnits("32G", 32L << 30)),
            ("""ParseSize_ShouldConvertProxmoxUnits ("512M", 512L << 20)""", () => ParseSize_ShouldConvertProxmoxUnits("512M", 512L << 20)),
            ("""ParseSize_ShouldConvertProxmoxUnits ("1.5T", (long)(1.5 * (1L << 40)))""", () => ParseSize_ShouldConvertProxmoxUnits("1.5T", (long)(1.5 * (1L << 40)))),
            ("""ParseSize_ShouldConvertProxmoxUnits ("4096", 4096L)""", () => ParseSize_ShouldConvertProxmoxUnits("4096", 4096L)),
            ("ParseSize_ShouldConvertProxmoxUnits (null, null)", () => ParseSize_ShouldConvertProxmoxUnits(null, null)));

        void Parse_WhenQemu_ShouldClassifyDisks()
        {
            var disks = GuestConfigParser.Parse(GuestType.Qemu, _Qemu).Disks.ToDictionary(d => d.Key);

            Assert.Multiple(() =>
            {
                Assert.That(disks["scsi0"].Storage, Is.EqualTo("ceph-vm"));
                Assert.That(disks["scsi0"].SizeBytes, Is.EqualTo(100L << 30));
                Assert.That(disks["scsi0"].Movable, Is.True);
                Assert.That(disks["efidisk0"].IsEfiOrTpm, Is.True);
                Assert.That(disks["ide2"].IsCdrom, Is.True);
                Assert.That(disks["ide2"].Movable, Is.False);
                Assert.That(disks["ide0"].IsCloudInit, Is.True);
                Assert.That(disks["ide0"].Movable, Is.False);
                Assert.That(disks["unused0"].IsUnused, Is.True);
                Assert.That(disks["unused0"].Movable, Is.False);
            });
        }

        void Parse_WhenLxc_ShouldUseHostnameRootfsAndIp()
        {
            var config = GuestConfigParser.Parse(GuestType.Lxc, new Dictionary<string, string>
            {
                ["hostname"] = "dns-01",
                ["rootfs"] = "ceph-vm:vm-200-disk-0,size=8G",
                ["net0"] = "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:01:A0:01,ip=10.0.120.50/24"
            });

            Assert.Multiple(() =>
            {
                Assert.That(config.Name, Is.EqualTo("dns-01"));
                Assert.That(config.Disks.Single().Key, Is.EqualTo("rootfs"));
                Assert.That(config.Networks.Single().Ip, Is.EqualTo("10.0.120.50/24"));
                Assert.That(config.Networks.Single().Mac, Is.EqualTo("BC:24:11:01:A0:01"));
            });
        }

        void Parse_WhenQemu_ShouldReadCpuMemoryAndFlags()
        {
            var config = GuestConfigParser.Parse(GuestType.Qemu, _Qemu);

            Assert.Multiple(() =>
            {
                Assert.That(config.Name, Is.EqualTo("dev-sql-01"));
                Assert.That(config.Cores, Is.EqualTo(4));
                Assert.That(config.Sockets, Is.EqualTo(2));
                Assert.That(config.MemoryMb, Is.EqualTo(8192));
                Assert.That(config.Onboot, Is.True);
                Assert.That(config.Agent, Is.True);
                Assert.That(config.Tags, Is.EqualTo(new[] { "prod", "app" }));
            });
        }

        void Parse_WhenACardIsUnplugged_ShouldFlagItWithoutLosingItsOptions()
        {
            var config = GuestConfigParser.Parse(GuestType.Qemu, new Dictionary<string, string>
            {
                ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,link_down=1,tag=20",
                ["net1"] = "e1000=BC:24:11:00:00:02,bridge=vmbr1"
            });

            Assert.Multiple(() =>
            {
                Assert.That(config.Networks.Select(n => (n.Key, n.LinkDown)), Is.EqualTo(new[] { ("net0", true), ("net1", false) }));
                Assert.That((config.Networks[0].Mac, config.Networks[0].Bridge, config.Networks[0].VlanTag, config.Networks[0].Firewall), Is.EqualTo(("BC:24:11:00:00:01", "vmbr0", (int?)20, true)));
            });
        }

        void Parse_WhenQemuNetwork_ShouldReadModelMacBridgeVlan()
        {
            var net = GuestConfigParser.Parse(GuestType.Qemu, _Qemu).Networks.Single();

            Assert.Multiple(() =>
            {
                Assert.That(net.Model, Is.EqualTo("virtio"));
                Assert.That(net.Mac, Is.EqualTo("BC:24:11:00:00:01"));
                Assert.That(net.Bridge, Is.EqualTo("vmbr0"));
                Assert.That(net.VlanTag, Is.EqualTo(20));
                Assert.That(net.Firewall, Is.True);
            });
        }

        void Parse_WhenAgentOptionIsInAnyOrder_ShouldReadTheSwitch(string agent, bool expected)
        {
            // "qm set --agent type=virtio,enabled=1" is kept as is in the configuration (entered order).
            var config = GuestConfigParser.Parse(GuestType.Qemu, new Dictionary<string, string> { ["agent"] = agent });

            Assert.That(config.Agent, Is.EqualTo(expected));
        }

        void Parse_WhenMemoryIsAPropertyString_ShouldReadTheCurrentAmount(string memory, long expected)
        {
            // Proxmox VE 8 and 9: "memory: [current=]<integer>" (qm.conf), the named form is kept as is if entered.
            var config = GuestConfigParser.Parse(GuestType.Qemu, new Dictionary<string, string> { ["memory"] = memory });

            Assert.That(config.MemoryMb, Is.EqualTo(expected));
        }

        void Parse_WhenVcpusIsSet_ShouldReadTheActiveVcpus()
        {
            var config = GuestConfigParser.Parse(GuestType.Qemu, new Dictionary<string, string> { ["sockets"] = "2", ["cores"] = "4", ["vcpus"] = "3" });

            Assert.That((config.Sockets, config.Cores, config.Vcpus), Is.EqualTo((2, 4, (int?)3)));
        }

        void Parse_WhenCoresAreAbsent_ShouldReadTheProxmoxDefault(GuestType type, int expected)
        {
            // VM: 1 core; container: without a limit (0), all the host's cores.
            Assert.That(GuestConfigParser.Parse(type, new Dictionary<string, string> { ["memory"] = "1024" }).Cores, Is.EqualTo(expected));
        }

        void Parse_WhenMemoryIsAbsent_ShouldReadTheProxmoxDefault(GuestType type)
        {
            Assert.That(GuestConfigParser.Parse(type, new Dictionary<string, string> { ["cores"] = "2" }).MemoryMb, Is.EqualTo(512));
        }

        void ParseSize_ShouldConvertProxmoxUnits(string? size, long? expected) =>
            Assert.That(GuestConfigParser.ParseSize(size), Is.EqualTo(expected));
    }

    [Test]
    public void ModeleHorsListeGardeLaMac()
    {
        var net = GuestConfigParser.ParseNetwork(GuestType.Qemu, "net0", "e1000-82545em=BC:24:11:00:00:09,bridge=vmbr1,tag=5,rate=12.5");
        Assert.Multiple(() =>
        {
            Assert.That(net.Model, Is.EqualTo("e1000-82545em"));
            Assert.That(net.Mac, Is.EqualTo("BC:24:11:00:00:09"));
            Assert.That(net.Bridge, Is.EqualTo("vmbr1"));
        });
    }
}
