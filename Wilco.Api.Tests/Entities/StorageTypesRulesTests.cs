using Entities.Validation;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Add a storage": each type and its POST /storage form, allowed contents, required fields, secrets kept quiet.</summary>
[TestFixture]
public sealed class StorageTypesRulesTests
{
    private static readonly string[] _Nodes = ["pve1", "pve2", "pve3"];

    private static Dictionary<string, string?> FormOf(StorageAddRequest request) =>
        StorageAddRules.Form(request).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static StorageAddRequest Smb() => new()
    {
        Type = StorageAddType.Cifs, Id = "smb-iso", Server = "nas.wilco.lan", Share = "isos", Username = "svc-wilco", Password = "p@ss word",
        Domain = "WILCO", Subdir = "/iso", Content = ["iso", "backup"]
    };

    [Test]
    public void Form_ForAnSmbShare_ShouldCarryShareCredentialsDomainAndSubdir()
    {
        var form = FormOf(Smb());

        Assert.That(form["type"], Is.EqualTo("cifs"));
        Assert.That(form["server"], Is.EqualTo("nas.wilco.lan"));
        Assert.That(form["share"], Is.EqualTo("isos"));
        Assert.That(form["username"], Is.EqualTo("svc-wilco"));
        Assert.That(form["password"], Is.EqualTo("p@ss word"));
        Assert.That(form["domain"], Is.EqualTo("WILCO"));
        Assert.That(form["subdir"], Is.EqualTo("/iso"));
        Assert.That(form["content"], Is.EqualTo("backup,iso"));
        Assert.That(form.ContainsKey("nodes") || form.ContainsKey("disable") || form.ContainsKey("prune-backups"), Is.False);
    }

    [Test]
    public void Form_ForAGuestSmbShare_ShouldSendNeitherUserNorPassword()
    {
        var form = FormOf(Smb() with { Username = "", Password = "", Domain = null, Subdir = null });

        Assert.That(form.Keys, Has.None.AnyOf("username", "password", "domain", "subdir"));
    }

    [Test]
    public void Form_WhenDisabledLimitedToNodesAndPruned_ShouldSayItToProxmox()
    {
        var form = FormOf(Smb() with { Enabled = false, Nodes = ["pve2", "pve1"], Retention = StorageRetention.Last7 });

        Assert.That(form["disable"], Is.EqualTo("1"));
        Assert.That(form["nodes"], Is.EqualTo("pve1,pve2"));
        Assert.That(form["prune-backups"], Is.EqualTo("keep-last=7"));
    }

    [Test]
    public void Form_WhenRetentionIsSetWithoutBackupContent_ShouldNotSendIt()
    {
        var form = FormOf(Smb() with { Content = ["iso"], Retention = StorageRetention.Last3 });

        Assert.That(form.ContainsKey("prune-backups"), Is.False);
    }

    [Test]
    public void Form_ForADirectory_ShouldDeclareAnExistingFolderWithoutCreatingIt()
    {
        var form = FormOf(new StorageAddRequest { Type = StorageAddType.Dir, Id = "archives", Path = "/mnt/archives", Nodes = ["pve1"], Content = ["backup"] });

        Assert.That(form["type"], Is.EqualTo("dir"));
        Assert.That(form["path"], Is.EqualTo("/mnt/archives"));
        Assert.That(form["create-base-path"], Is.EqualTo("0"));
        Assert.That(form["nodes"], Is.EqualTo("pve1"));
        Assert.That(form.ContainsKey("shared"), Is.False);
        Assert.That(form.ContainsKey("server"), Is.False);
    }

    [Test]
    public void Form_ForASharedDirectory_ShouldSetShared()
    {
        var form = FormOf(new StorageAddRequest { Type = StorageAddType.Dir, Id = "nas", Path = "/mnt/nas", Shared = true, Content = ["iso"] });

        Assert.That(form["shared"], Is.EqualTo("1"));
    }

    [Test]
    public void Form_ForLvmThinAndZfs_ShouldNameTheExistingGroupAndPool()
    {
        var lvm = FormOf(new StorageAddRequest
        {
            Type = StorageAddType.LvmThin, Id = "lvm-data", VolumeGroup = "vg-data", ThinPool = "data", Nodes = ["pve1"], Content = ["rootdir", "images"]
        });
        var zfs = FormOf(new StorageAddRequest
        {
            Type = StorageAddType.ZfsPool, Id = "zfs-tank", Pool = "tank/vm", Sparse = true, BlockSize = "16k", Nodes = ["pve1"], Content = ["images"]
        });

        Assert.That((lvm["type"], lvm["vgname"], lvm["thinpool"], lvm["content"]), Is.EqualTo(("lvmthin", "vg-data", "data", "images,rootdir")));
        Assert.That((zfs["type"], zfs["pool"], zfs["sparse"], zfs["blocksize"]), Is.EqualTo(("zfspool", "tank/vm", "1", "16k")));
    }

    [Test]
    public void Form_ForAnExistingLvmGroup_ShouldDeclareItOnTheChosenNodesWithoutABase()
    {
        var request = new StorageAddRequest { Type = StorageAddType.Lvm, Id = "lvm-lab", VolumeGroup = "vg-data", Nodes = ["pve1"], Content = ["images"] };

        var form = FormOf(request);

        Assert.That((form["type"], form["vgname"], form["nodes"], form["content"]), Is.EqualTo(("lvm", "vg-data", "pve1", "images")));
        Assert.That(form.ContainsKey("base"), Is.False);
        Assert.That(StorageAddRules.Validate(request with { Nodes = [] }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(request with { VolumeGroup = "vg data" }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(request, [], clusterNodes: _Nodes), Is.Null);
        Assert.That(StorageAddRules.Describe(request), Is.EqualTo("LVM vg-data (pve1)"));
    }

    [Test]
    public void Form_ForManagedAndExternalCeph_ShouldOnlySendMonitorsAndKeyForAnExternalCluster()
    {
        var managed = FormOf(new StorageAddRequest { Type = StorageAddType.Rbd, Id = "ceph-vm", Pool = "vm", Krbd = true, Content = ["images", "rootdir"] });
        var external = FormOf(new StorageAddRequest
        {
            Type = StorageAddType.CephFs, Id = "cephfs-ext", FsName = "cephfs", Monitors = "10.0.0.1 10.0.0.2", Username = "admin", Keyring = "AQBxyz==",
            Content = ["backup"]
        });

        Assert.That((managed["type"], managed["pool"], managed["krbd"]), Is.EqualTo(("rbd", "vm", "1")));
        Assert.That(managed.Keys, Has.None.AnyOf("monhost", "keyring", "username"));
        Assert.That((external["type"], external["fs-name"], external["monhost"], external["username"], external["keyring"]),
            Is.EqualTo(("cephfs", "cephfs", "10.0.0.1 10.0.0.2", "admin", "AQBxyz==")));
    }

    [Test]
    public void Form_ForIscsi_ShouldFixTheContentFromTheLunChoice()
    {
        var direct = FormOf(new StorageAddRequest { Type = StorageAddType.Iscsi, Id = "san", Portal = "10.0.0.60", Target = "iqn.2026-01.com.example:vm" });
        var below = FormOf(new StorageAddRequest
        {
            Type = StorageAddType.Iscsi, Id = "san2", Portal = "10.0.0.60:3260", Target = "iqn.2026-01.com.example:vm", UseLunsDirectly = false
        });

        Assert.That((direct["type"], direct["portal"], direct["target"], direct["content"]), Is.EqualTo(("iscsi", "10.0.0.60", "iqn.2026-01.com.example:vm", "images")));
        Assert.That(below["content"], Is.EqualTo("none"));
    }

    [Test]
    public void Form_ForAPbsOnAnotherPort_ShouldSendThePort()
    {
        var form = FormOf(new StorageAddRequest
        {
            Type = StorageAddType.Pbs, Id = "pbs", Server = "pbs.lan", Datastore = "backups", Username = "s@pbs", Password = "x", Port = 8443,
            Fingerprint = "a5:3c:17:9e:2b:44:0f:81:6d:c2:97:30:5e:b8:14:aa:6f:02:d9:3b:71:c4:58:e6:0a:9d:23:f1:bc:47:86:15"
        });

        Assert.That(form["port"], Is.EqualTo("8443"));
    }

    [Test]
    public void ContentsFor_ShouldOfferOnlyWhatEachTypeAccepts()
    {
        Assert.That(StorageAddRules.ContentsFor(StorageAddType.Cifs), Is.EquivalentTo(new[] { "images", "rootdir", "backup", "iso", "vztmpl", "snippets", "import" }));
        Assert.That(StorageAddRules.ContentsFor(StorageAddType.LvmThin), Is.EquivalentTo(new[] { "images", "rootdir" }));
        Assert.That(StorageAddRules.ContentsFor(StorageAddType.ZfsPool), Is.EquivalentTo(new[] { "images", "rootdir" }));
        Assert.That(StorageAddRules.ContentsFor(StorageAddType.CephFs), Does.Not.Contain("images"));
        Assert.That(StorageAddRules.ContentsFor(StorageAddType.Pbs), Is.EqualTo(new[] { "backup" }));
    }

    [Test]
    public void Validate_WhenALocalTypeHasNoNode_ShouldAskForOne()
    {
        var dir = new StorageAddRequest { Type = StorageAddType.Dir, Id = "archives", Path = "/mnt/archives", Content = ["backup"] };

        Assert.That(StorageAddRules.Validate(dir, [], clusterNodes: _Nodes), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(dir with { Shared = true }, [], clusterNodes: _Nodes), Is.Null);
        Assert.That(StorageAddRules.Validate(dir with { Nodes = ["pve1"] }, [], clusterNodes: _Nodes), Is.Null);
        Assert.That(StorageAddRules.Validate(dir with { Nodes = ["pve9"] }, [], clusterNodes: _Nodes), Is.Not.Null);
    }

    [Test]
    public void Validate_WhenAFieldOfANewTypeIsWrong_ShouldRefuse()
    {
        Assert.That(StorageAddRules.Validate(Smb(), []), Is.Null);
        Assert.That(StorageAddRules.Validate(Smb() with { Share = "" }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(Smb() with { Share = "a/b" }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(Smb() with { Subdir = "iso" }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(Smb() with { Content = ["images", "zz"] }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(new StorageAddRequest { Type = StorageAddType.Dir, Id = "d", Path = "relatif", Shared = true, Content = ["iso"] }, []),
            Is.Not.Null);
        Assert.That(StorageAddRules.Validate(new StorageAddRequest { Type = StorageAddType.Dir, Id = "d", Path = "/mnt/../etc", Shared = true, Content = ["iso"] }, []),
            Is.Not.Null);
        Assert.That(StorageAddRules.Validate(new StorageAddRequest
        {
            Type = StorageAddType.LvmThin, Id = "l", VolumeGroup = "vg", ThinPool = "", Nodes = ["pve1"], Content = ["images"]
        }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(new StorageAddRequest { Type = StorageAddType.LvmThin, Id = "l", VolumeGroup = "vg", ThinPool = "data", Nodes = ["pve1"], Content = ["iso"] }, []),
            Is.Not.Null);
        Assert.That(StorageAddRules.Validate(new StorageAddRequest { Type = StorageAddType.Rbd, Id = "r", Pool = "vm", Monitors = "10.0.0.1", Content = ["images"] }, []),
            Is.Not.Null, "Ceph externe sans clé");
        Assert.That(StorageAddRules.Validate(new StorageAddRequest { Type = StorageAddType.Iscsi, Id = "i", Portal = "10.0.0.60", Target = "pas un iqn" }, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(Smb() with { Retention = "keep-forever" }, []), Is.Not.Null);
    }

    [Test]
    public void Describe_ShouldNeverShowThePasswordOrTheCephKey()
    {
        var smb = StorageAddRules.Describe(Smb());
        var ceph = StorageAddRules.Describe(new StorageAddRequest { Type = StorageAddType.Rbd, Id = "r", Pool = "vm", Monitors = "10.0.0.1", Keyring = "AQBsecret==" });
        var text = Smb().ToString() + new StorageAddRequest { Keyring = "AQBsecret==" };

        Assert.That(smb, Does.Contain("nas.wilco.lan").And.Not.Contain("p@ss"));
        Assert.That(ceph, Does.Not.Contain("AQBsecret"));
        Assert.That(text, Does.Not.Contain("p@ss").And.Not.Contain("AQBsecret"));
    }
}

/// <summary>"dir-create": only folders under an allowed root are created, and the script keeps the same pattern.</summary>
[TestFixture]
public sealed class StorageDirCreateRulesTests
{
    [TestCase("/mnt/archives", true)]
    [TestCase("/mnt/disque-2/sauvegardes", true)]
    [TestCase("/var/lib/vz/extra", true)]
    [TestCase("/srv/iso", true)]
    [TestCase("/mnt", false)]
    [TestCase("/", false)]
    [TestCase("/etc/pve", false)]
    [TestCase("/root/x", false)]
    [TestCase("/usr/local/x", false)]
    [TestCase("/mnt/../etc", false)]
    [TestCase("/mnt/./x", false)]
    [TestCase("/mnt/a b", false)]
    [TestCase("/mnt/x;rm -rf /", false)]
    [TestCase("mnt/x", false)]
    [TestCase("/mnt/.hidden", false)]
    public void IsCreatableDir_ShouldOnlyAllowFoldersUnderAPermittedRoot(string path, bool allowed) =>
        Assert.That(ProxmoxValidator.IsCreatableDir(path), Is.EqualTo(allowed));

    [Test]
    public void Script_ShouldCheckTheSamePatternAsTheApplication()
    {
        var script = NodeSshRules.NodeScript();

        Assert.That(script, Does.Contain($"dir-create) printf '%s' \"$arg\" | LC_ALL=C grep -Eq '{ProxmoxValidator.CreatableDirPattern}'"));
        Assert.That(NodeSshRules.Modifies(NodeSshCommand.DirCreate), Is.True, "écriture : armement et audit");
    }

    [Test]
    public void Validate_WhenTheFolderIsToBeCreatedOutsideAPermittedRoot_ShouldRefuse()
    {
        var request = new StorageAddRequest
        {
            Type = StorageAddType.Dir, Id = "extra", Path = "/opt/extra", Nodes = ["pve1"], Content = ["backup"], CreateFolder = true
        };

        Assert.That(StorageAddRules.Validate(request, []), Is.Not.Null);
        Assert.That(StorageAddRules.Validate(request with { CreateFolder = false }, []), Is.Null, "déclarer un dossier existant reste permis");
        Assert.That(StorageAddRules.Validate(request with { Path = "/mnt/extra" }, []), Is.Null);
    }
}

/// <summary>The SMB password travels in the scan/cifs request (GET imposed by Proxmox): never in a log.</summary>
[TestFixture]
public sealed class ProxmoxPathsForLogTests
{
    [Test]
    public void ForLog_WhenTheQueryCarriesAPasswordOrAKey_ShouldMaskOnlyTheirValues()
    {
        var path = "nodes/pve1/scan/cifs?server=nas&username=svc&password=p%40ss&domain=LAB";

        Assert.That(Wilco.Connecteur.Proxmox.ProxmoxPaths.ForLog(path), Is.EqualTo("nodes/pve1/scan/cifs?server=nas&username=svc&password=***&domain=LAB"));
        Assert.That(Wilco.Connecteur.Proxmox.ProxmoxPaths.ForLog("storage?keyring=AQB"), Is.EqualTo("storage?keyring=***"));
        Assert.That(Wilco.Connecteur.Proxmox.ProxmoxPaths.ForLog("nodes/pve1/qemu"), Is.EqualTo("nodes/pve1/qemu"));
    }
}
