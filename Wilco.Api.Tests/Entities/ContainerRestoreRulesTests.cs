using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Restore over a container: every volume the backup does not hold is named, since Proxmox would erase it.</summary>
[TestFixture]
public sealed class ContainerRestoreRulesTests
{
    private const string Backup = "arch: amd64\nmp0: ceph:vm-200-disk-1,mp=/srv/data,backup=1,size=8G\nmp1: ceph:vm-200-disk-2,mp=/var/log,size=1G\nrootfs: ceph:vm-200-disk-0,size=8G\n";

    [TestCase("mp0", "ceph:vm-200-disk-1,mp=/srv/data,backup=1,size=8G", null)]
    [TestCase("mp3", "ceph:vm-200-disk-9,mp=/srv/data,backup=1,size=8G", null, TestName = "même chemin sous une autre clé : dans la sauvegarde")]
    [TestCase("mp0", "/tank/films,mp=/films", null, TestName = "dossier de l'hôte : la restauration n'y touche pas")]
    [TestCase("net0", "name=eth0,bridge=vmbr0", null)]
    [TestCase("mp0", "ceph:vm-200-disk-1,mp=/srv/data,size=8G", "mp0 (/srv/data)")]
    [TestCase("mp0", "ceph:vm-200-disk-1,mp=/srv/data,backup=0", "mp0 (/srv/data)")]
    [TestCase("mp1", "ceph:vm-200-disk-2,mp=/var/log,backup=1", "mp1 (/var/log)", TestName = "coché depuis, absent de cette sauvegarde")]
    [TestCase("unused0", "ceph:vm-200-disk-5", "unused0 (ceph:vm-200-disk-5)")]
    public void Lost_ShouldNameTheVolumesTheBackupDoesNotHold(string key, string value, string? lost)
    {
        var current = new Dictionary<string, string> { ["rootfs"] = "ceph:vm-200-disk-0,size=8G", [key] = value };

        Assert.That(ContainerRestoreRules.Lost(current, Backup), Is.EqualTo(lost is null ? Array.Empty<string>() : [lost]));
    }
}
