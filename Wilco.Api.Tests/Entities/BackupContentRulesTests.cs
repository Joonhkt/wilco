using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Content of a backup read before restore (vzdump/extractconfig configuration).</summary>
[TestFixture]
public sealed class BackupContentRulesTests
{
    private const string Vm = """
                              boot: order=scsi0;net0
                              cores: 2
                              sockets: 2
                              ide2: none,media=cdrom
                              memory: 4096
                              name: app-demo1
                              net0: virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20
                              ostype: l26
                              scsi0: ceph-vm:vm-101-disk-0,discard=on,size=32G
                              scsi1: ceph-vm:vm-101-disk-1,backup=0,size=100G
                              #qmdump#map:scsi0:drive-scsi0:ceph-vm:raw:

                              [avant-maj]
                              cores: 1
                              scsi2: local:vm-101-disk-9,size=1G
                              """;

    private const string Ct = """
                              arch: amd64
                              cores: 1
                              hostname: web-ct
                              memory: 512
                              mp0: local-lvm:vm-141-disk-1,mp=/data,size=8G
                              mp1: /srv/partage,mp=/partage
                              net0: name=eth0,bridge=vmbr1,hwaddr=BC:24:11:00:00:02,ip=dhcp,type=veth
                              rootfs: local-lvm:vm-141-disk-0,size=4G
                              """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenAVmConfig_ShouldReadResourcesDisksAndNicsWithoutCdromOrSnapshots", Parse_WhenAVmConfig_ShouldReadResourcesDisksAndNicsWithoutCdromOrSnapshots),
            ("Parse_WhenAContainerConfig_ShouldReadRootfsAndVolumesButNotBindMounts", Parse_WhenAContainerConfig_ShouldReadRootfsAndVolumesButNotBindMounts),
            ("Parse_WhenEmptyOrNull_ShouldGiveAnEmptyContent", Parse_WhenEmptyOrNull_ShouldGiveAnEmptyContent),
            ("Vcpus_ShouldMultiplySocketsAndCores", Vcpus_ShouldMultiplySocketsAndCores));

        void Parse_WhenAVmConfig_ShouldReadResourcesDisksAndNicsWithoutCdromOrSnapshots()
        {
            var content = BackupContentRules.Parse(Vm);
            Assert.Multiple(() =>
            {
                Assert.That(content.Name, Is.EqualTo("app-demo1"));
                Assert.That(content.Cores, Is.EqualTo(2), "le cœur de l'état courant, pas celui de l'instantané");
                Assert.That(content.MemoryMb, Is.EqualTo(4096));
                Assert.That(content.OsType, Is.EqualTo("l26"));
                Assert.That(content.Disks.Select(d => $"{d.Key}|{d.Storage}|{d.Size}|{d.Excluded}"),
                    Is.EqualTo(new[] { "scsi0|ceph-vm|32G|False", "scsi1|ceph-vm|100G|True" }));
                Assert.That(content.Nics.Single(), Is.EqualTo(new global::Entities.Models.BackupContentNic("net0", "virtio", "vmbr0", 20)));
                Assert.That(content.Error, Is.Null);
            });
        }

        void Parse_WhenAContainerConfig_ShouldReadRootfsAndVolumesButNotBindMounts()
        {
            var content = BackupContentRules.Parse(Ct);
            Assert.Multiple(() =>
            {
                Assert.That(content.Name, Is.EqualTo("web-ct"));
                Assert.That(content.Disks.Select(d => d.Key), Is.EqualTo(new[] { "mp0", "rootfs" }));
                Assert.That(content.Nics.Single().Model, Is.EqualTo("eth0"));
                Assert.That(content.Nics.Single().Tag, Is.Null);
            });
        }

        void Parse_WhenEmptyOrNull_ShouldGiveAnEmptyContent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupContentRules.Parse(null).Disks, Is.Empty);
                Assert.That(BackupContentRules.Parse("").Name, Is.Null);
            });
        }

        void Vcpus_ShouldMultiplySocketsAndCores()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupContentRules.Vcpus(BackupContentRules.Parse(Vm)), Is.EqualTo(4));
                Assert.That(BackupContentRules.Vcpus(BackupContentRules.Parse(Ct)), Is.EqualTo(1));
                Assert.That(BackupContentRules.Vcpus(BackupContentRules.Parse("")), Is.Null);
            });
        }
    }
}
