using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class RestoreAccessRulesTests
{
    // Real text of GET nodes/{node}/vzdump/extractconfig of a VMA archive (qemu-server.conf, then the #qmdump#map lines).
    private const string VmaConfig = """
                                     #Serveur%20OldBrand
                                     agent: 1
                                     boot: order=scsi0;ide2;net0
                                     cores: 4
                                     ide2: local:iso/virtio-win.iso,media=cdrom,size=612M
                                     memory: 16384
                                     name: vm-app-01
                                     net0: virtio=BC:24:11:3A:5E:01,bridge=DEMO,firewall=1
                                     net1: virtio=BC:24:11:3A:5E:02,bridge=vmbr0,tag=20
                                     net2: e1000=BC:24:11:3A:5E:03
                                     scsi0: ceph-vm:vm-5005-disk-0,cache=writeback,discard=on,size=80G
                                     scsi1: none,media=disk
                                     efidisk0: ceph-vm:vm-5005-disk-1,efitype=4m,size=1M
                                     unused0: local-lvm:vm-5005-disk-9
                                     #qmdump#map:efidisk0:drive-efidisk0:ceph-vm:raw:
                                     #qmdump#map:scsi0:drive-scsi0:ceph-vm:raw:
                                     #qmdump#map:scsi2:drive-scsi2:local-lvm:raw:

                                     [avant-maj]
                                     net0: virtio=BC:24:11:3A:5E:01,bridge=ANCIEN
                                     scsi0: nfs-vm:vm-5005-disk-0,size=80G
                                     """;

    private const string LxcConfig = """
                                     arch: amd64
                                     hostname: ct-outils
                                     mp0: local-lvm:vm-200-disk-1,mp=/data,size=20G
                                     mp1: /mnt/partage,mp=/partage
                                     net0: name=eth0,bridge=vnet20,hwaddr=BC:24:11:00:A1:01,ip=dhcp,type=veth
                                     rootfs: ceph-ct:vm-200-disk-0,size=8G
                                     """;

    [Test]
    public void RootFsStorage_WhenAContainerConfig_ShouldGiveTheRootStorageNotTheMountPoints()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RestoreAccessRules.RootFsStorage(LxcConfig), Is.EqualTo("ceph-ct"));
            Assert.That(RestoreAccessRules.RootFsStorage(VmaConfig), Is.Null);
        });
    }

    [Test]
    public void ContainerStorage_WhenTheCurrentStorageAcceptsContainers_ShouldKeepItEvenIfTheBackupWasElsewhere()
    {
        Assert.That(RestoreAccessRules.ContainerStorage("ceph-ct", "local-lvm", ["local-lvm", "ceph-ct"]), Is.EqualTo("ceph-ct"));
    }

    [Test]
    public void ContainerStorage_WhenTheCurrentStorageIsUnusable_ShouldFallBackToTheBackupStorage()
    {
        Assert.That(RestoreAccessRules.ContainerStorage("local", "local-lvm", ["local-lvm"]), Is.EqualTo("local-lvm"));
    }

    [Test]
    public void ContainerStorage_WhenTheCurrentConfigIsUnreadable_ShouldUseTheBackupStorage()
    {
        Assert.That(RestoreAccessRules.ContainerStorage(null, "local-lvm", ["local-lvm"]), Is.EqualTo("local-lvm"));
    }

    [Test]
    public void ContainerStorage_WhenNeitherStorageAcceptsContainers_ShouldGiveNothingNeverLocal()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RestoreAccessRules.ContainerStorage("local", "nfs-backup", ["local-lvm"]), Is.Null);
            Assert.That(RestoreAccessRules.ContainerStorage(null, null, ["local-lvm"]), Is.Null);
            Assert.That(RestoreAccessRules.ContainerStorage("ceph-ct", "local-lvm", []), Is.Null);
        });
    }

    [Test]
    public void ParseConfig_WhenAVmaArchive_ShouldGiveItsNicsAndDiskStoragesButNotItsSnapshotsOrCdrom()
    {
        var config = RestoreAccessRules.ParseConfig(VmaConfig);

        Assert.Multiple(() =>
        {
            Assert.That(config.Nics, Is.EqualTo(new[] { new RestoreNic("net0", "DEMO", null), new RestoreNic("net1", "vmbr0", 20) }), "net2 sans pont ignorée");
            Assert.That(config.Storages, Is.EqualTo(new[] { "ceph-vm", "local-lvm" }), "ni le CD, ni « none », ni l'instantané, ni unused");
        });
    }

    [Test]
    public void ParseConfig_WhenAContainer_ShouldReadRootfsAndVolumesButNotBindMounts()
    {
        var config = RestoreAccessRules.ParseConfig(LxcConfig.Replace("\n", "\r\n", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(config.Nics, Is.EqualTo(new[] { new RestoreNic("net0", "vnet20", null) }));
            Assert.That(config.Storages, Is.EquivalentTo(new[] { "local-lvm", "ceph-ct" }));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    public void ParseConfig_WhenEmpty_ShouldAskForNothing(string? text)
    {
        var config = RestoreAccessRules.ParseConfig(text);

        Assert.That(RestoreAccessRules.Required(config, new Dictionary<string, string?>(), "ceph-vm"), Is.Empty);
    }

    [Test]
    public void Required_WhenANicIsAnSdnVnet_ShouldAskSdnUseOnItsZoneAndLocalNetworkForABridge()
    {
        var config = RestoreAccessRules.ParseConfig(VmaConfig);
        var zones = new Dictionary<string, string?> { ["DEMO"] = "Demo" };

        var rights = RestoreAccessRules.Required(config, zones, null);

        Assert.That(rights, Is.EqualTo(new[]
        {
            new RestoreRight("/sdn/zones/Demo/DEMO", "SDN.Use"), new RestoreRight("/sdn/zones/localnetwork/vmbr0/20", "SDN.Use"),
            new RestoreRight("/storage/ceph-vm", "Datastore.AllocateSpace"), new RestoreRight("/storage/local-lvm", "Datastore.AllocateSpace")
        }));
    }

    [Test]
    public void Required_WhenATargetStorageIsChosen_ShouldAskOnlyForIt()
    {
        var rights = RestoreAccessRules.Required(RestoreAccessRules.ParseConfig(VmaConfig), new Dictionary<string, string?>(), " nfs-vm ");

        Assert.That(rights.Where(r => r.Privilege == RestoreAccessRules.AllocateSpace).Select(r => r.Path), Is.EqualTo(new[] { "/storage/nfs-vm" }));
    }

    [Test]
    public void Missing_WhenTheTokenLacksSdnUseOnTheZone_ShouldNameTheRightLikeProxmox()
    {
        var required = RestoreAccessRules.Required(RestoreAccessRules.ParseConfig(VmaConfig), new Dictionary<string, string?> { ["DEMO"] = "Demo" }, "ceph-vm");
        var all = new HashSet<string>(StringComparer.Ordinal) { "SDN.Use", "Datastore.AllocateSpace", "VM.Allocate" };
        var privileges = new Dictionary<string, IReadOnlySet<string>>
        {
            ["/sdn/zones/Demo/DEMO"] = new HashSet<string>(StringComparer.Ordinal) { "SDN.Audit" },
            ["/sdn/zones/localnetwork/vmbr0/20"] = all,
            ["/storage/ceph-vm"] = all
        };

        var missing = RestoreAccessRules.Missing(required, privileges);

        Assert.Multiple(() =>
        {
            Assert.That(missing, Is.EqualTo(new[] { new RestoreRight("/sdn/zones/Demo/DEMO", "SDN.Use") }));
            Assert.That(RestoreAccessRules.Describe(missing), Is.EqualTo("SDN.Use sur /sdn/zones/Demo/DEMO"));
        });
    }

    [Test]
    public void Missing_WhenAPathWasNotRead_ShouldCountItAsMissing()
    {
        var required = new[] { new RestoreRight("/storage/ceph-vm", RestoreAccessRules.AllocateSpace) };

        Assert.That(RestoreAccessRules.Missing(required, new Dictionary<string, IReadOnlySet<string>>()), Is.EqualTo(required));
    }
}
