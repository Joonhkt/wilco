using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Edit" and "Remove from Proxmox" for a storage: configuration read, PUT /storage/{id} form, and refusal while VM
///     disks (or ISOs in a drive) are on it (PO: refusal with the list of VMs, never "warn and continue").
/// </summary>
[TestFixture]
public sealed class StorageEditRulesTests
{
    private static readonly string[] _Cluster = ["pve1", "pve2", "pve3"];

    private static StorageUseDto Vm(int id, string name, string node, params string[] disks) => new() { VmId = id, Name = name, Node = node, Disks = disks };

    private static StorageEditFormDto NfsVm(params StorageUseDto[] uses) => StorageEditRules.Read("nfs-vm",
        new Dictionary<string, string>
        {
            ["type"] = "nfs", ["server"] = "10.0.0.50", ["export"] = "/export/vm", ["content"] = "images,backup,iso", ["shared"] = "1"
        }, _Cluster, uses);

    private static StorageEditRequest Same(StorageEditFormDto form) =>
        new() { Content = form.Content, Nodes = form.Nodes, Enabled = form.Enabled, Retention = form.Retention };

    private static Dictionary<string, string?> FormOf(StorageEditFormDto current, StorageEditRequest request) =>
        StorageEditRules.Form(current, request).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    [Test]
    public void Read_ShouldParseTheProxmoxConfiguration()
    {
        var form = StorageEditRules.Read("smb", new Dictionary<string, string>
        {
            ["type"] = "cifs", ["server"] = "nas", ["share"] = "isos", ["content"] = "iso,backup", ["nodes"] = "pve1,pve2", ["disable"] = "1",
            ["prune-backups"] = "keep-last=7"
        }, _Cluster, []);

        Assert.That(form.Target, Is.EqualTo("//nas/isos"));
        Assert.That(form.Content, Is.EquivalentTo(new[] { "iso", "backup" }));
        Assert.That(form.Nodes, Is.EqualTo(new[] { "pve1", "pve2" }));
        Assert.That(form.Enabled, Is.False);
        Assert.That(form.Retention, Is.EqualTo(StorageRetention.Last7));
        Assert.That(form.Shared, Is.True, "un SMB est toujours partagé");
    }

    [Test]
    public void Read_WhenThePruneSettingIsUnknown_ShouldKeepItAsCustom()
    {
        var form = StorageEditRules.Read("n", new Dictionary<string, string> { ["type"] = "nfs", ["content"] = "backup", ["prune-backups"] = "keep-hourly=5" }, _Cluster, []);

        Assert.That(form.Retention, Is.EqualTo(StorageRetention.Custom));
        Assert.That(FormOf(form, Same(form)).ContainsKey("prune-backups"), Is.False, "un réglage posé ailleurs n'est pas écrasé");
    }

    [Test]
    public void Refusals_WhenNothingIsOnTheStorage_ShouldAllowEverything()
    {
        var form = NfsVm();

        Assert.That(StorageEditRules.Refusals(form, new StorageEditRequest { Content = ["backup"], Nodes = ["pve1"], Enabled = false }), Is.Empty);
    }

    [Test]
    public void Refusals_WhenRemovingVmDisksContentWithDisksOnIt_ShouldListTheVms()
    {
        var form = NfsVm(Vm(101, "web-01", "pve1", "scsi0", "scsi1"), Vm(102, "db-02", "pve2", "scsi0"));

        var refusals = StorageEditRules.Refusals(form, Same(form) with { Content = ["backup", "iso"] });

        Assert.That(refusals, Has.Count.EqualTo(1));
        Assert.That(refusals[0], Does.Contain("web-01").And.Contain("db-02"));
    }

    [Test]
    public void Refusals_WhenRemovingContainersContent_ShouldOnlyLookAtContainers()
    {
        var form = NfsVm(Vm(101, "web-01", "pve1", "scsi0")) with { Content = ["images", "rootdir"] };

        Assert.That(StorageEditRules.Refusals(form, Same(form) with { Content = ["images"] }), Is.Empty);
        var withCt = form with { Uses = [new StorageUseDto { VmId = 200, Name = "ct-dns", Node = "pve1", IsContainer = true, Disks = ["rootfs"] }] };
        Assert.That(StorageEditRules.Refusals(withCt, Same(withCt) with { Content = ["images"] }).Single(), Does.Contain("ct-dns"));
    }

    [Test]
    public void Refusals_WhenRemovingIsoContentWithAnIsoInADrive_ShouldRefuse()
    {
        var form = NfsVm(new StorageUseDto { VmId = 103, Name = "mail-01", Node = "pve3", Drives = ["ide2"] });

        Assert.That(StorageEditRules.Refusals(form, Same(form) with { Content = ["images", "backup"] }).Single(), Does.Contain("mail-01"));
    }

    [Test]
    public void Refusals_WhenRemovingANodeWhoseVmsHaveADiskThere_ShouldRefuseOnlyThatNode()
    {
        var form = NfsVm(Vm(101, "mail-01", "pve2", "scsi0"), Vm(102, "mail-02", "pve2", "scsi0"), Vm(103, "web-01", "pve1", "scsi0"));

        var refusals = StorageEditRules.Refusals(form, Same(form) with { Nodes = ["pve1", "pve3"] });

        Assert.That(refusals, Has.Count.EqualTo(1));
        Assert.That(refusals[0], Does.Contain("pve2").And.Contain("mail-01").And.Contain("mail-02").And.Not.Contain("web-01"));
    }

    [Test]
    public void Refusals_WhenDisablingWithDisksOnIt_ShouldRefuseEvenIfTheVmsAreStopped()
    {
        var form = NfsVm(Vm(101, "web-01", "pve1", "scsi0") with { Running = false });

        Assert.That(StorageEditRules.Refusals(form, Same(form) with { Enabled = false }).Single(), Does.Contain("web-01"));
    }

    [Test]
    public void Refusals_WhenAlreadyDisabled_ShouldNotRefuseKeepingItDisabled()
    {
        var form = NfsVm(Vm(101, "web-01", "pve1", "scsi0")) with { Enabled = false };

        Assert.That(StorageEditRules.Refusals(form, Same(form)), Is.Empty);
    }

    [Test]
    public void Refusals_WhenManyVms_ShouldNameTwoAndCountTheOthers()
    {
        var uses = Enumerable.Range(1, 12).Select(i => Vm(100 + i, $"vm-{i:00}", "pve1", "scsi0")).ToArray();
        var form = NfsVm(uses);

        var refusal = StorageEditRules.Refusals(form, Same(form) with { Enabled = false }).Single();

        Assert.That(refusal, Does.Contain("vm-01").And.Contain("vm-02").And.Contain("10").And.Not.Contain("vm-03"));
    }

    [Test]
    public void Form_ShouldSendContentNodesAndEnableState()
    {
        var form = NfsVm();

        var limited = FormOf(form, new StorageEditRequest { Content = ["iso", "backup"], Nodes = ["pve2", "pve1"], Enabled = false, Retention = StorageRetention.Last3 });
        var everywhere = FormOf(form, Same(form));

        Assert.That((limited["content"], limited["nodes"], limited["disable"], limited["prune-backups"]), Is.EqualTo(("backup,iso", "pve1,pve2", "1", "keep-last=3")));
        Assert.That(everywhere["delete"], Is.EqualTo("nodes,disable"));
        Assert.That(everywhere.ContainsKey("nodes") || everywhere.ContainsKey("disable"), Is.False);
    }

    [Test]
    public void Form_WhenAllClusterNodesAreChecked_ShouldMeanAllNodes()
    {
        var form = NfsVm();

        Assert.That(FormOf(form, Same(form) with { Nodes = _Cluster })["delete"], Is.EqualTo("nodes,disable"));
    }

    [Test]
    public void Form_ForAPbs_ShouldNotTouchItsFixedContent()
    {
        var form = StorageEditRules.Read("pbs", new Dictionary<string, string> { ["type"] = "pbs", ["content"] = "backup", ["server"] = "pbs", ["datastore"] = "ds" }, _Cluster, []);

        Assert.That(FormOf(form, Same(form)).ContainsKey("content"), Is.False);
        Assert.That(form.Target, Is.EqualTo("pbs:ds"));
    }

    [Test]
    public void Validate_ShouldRefuseAnEmptyContentAnUnknownNodeOrARefusal()
    {
        var form = NfsVm(Vm(101, "web-01", "pve1", "scsi0"));

        Assert.That(StorageEditRules.Validate(form, Same(form)), Is.Null);
        Assert.That(StorageEditRules.Validate(form, Same(form) with { Content = [] }), Is.Not.Null);
        Assert.That(StorageEditRules.Validate(form, Same(form) with { Nodes = ["pve9"] }), Is.Not.Null);
        Assert.That(StorageEditRules.Validate(form, Same(form) with { Enabled = false }), Does.Contain("web-01"));
    }

    [Test]
    public void AuditAction_ShouldTellEnableDisableAndEdit()
    {
        var form = NfsVm();

        Assert.That(StorageEditRules.AuditAction(form, Same(form) with { Enabled = false }), Is.EqualTo(AuditActions.StorageDisable));
        Assert.That(StorageEditRules.AuditAction(form with { Enabled = false }, Same(form)), Is.EqualTo(AuditActions.StorageEnable));
        Assert.That(StorageEditRules.AuditAction(form, Same(form) with { Content = ["iso"] }), Is.EqualTo(AuditActions.StorageEdit));
    }

    [Test]
    public void Uses_ShouldKeepOnlyTheDisksAndIsoDrivesOfThisStorage()
    {
        var disks = new[]
        {
            new GuestDisk { Key = "scsi0", Storage = "nfs-vm", Volume = "101/vm-101-disk-0.qcow2" },
            new GuestDisk { Key = "scsi1", Storage = "local-lvm", Volume = "vm-101-disk-1" },
            new GuestDisk { Key = "ide2", Storage = "nfs-vm", Volume = "iso/debian.iso", IsCdrom = true },
            new GuestDisk { Key = "ide0", Storage = "nfs-vm", Volume = "vm-101-cloudinit", IsCdrom = true, IsCloudInit = true }
        };

        var uses = StorageEditRules.Uses("nfs-vm", [(101, "web-01", "pve1", false, true, disks), (102, "db-02", "pve1", false, false, [disks[1]])]);

        Assert.That(uses, Has.Count.EqualTo(1));
        Assert.That(uses[0].Disks, Is.EqualTo(new[] { "ide0", "scsi0" }));
        Assert.That(uses[0].Drives, Is.EqualTo(new[] { "ide2" }));
    }

    [Test]
    public void RemovalRefusal_WhenDisksOrDrivesAreOnIt_ShouldRefuseWithTheVms()
    {
        Assert.That(StorageEditRules.RemovalRefusal("nfs-vm", []), Is.Null);
        Assert.That(StorageEditRules.RemovalRefusal("nfs-vm", [Vm(101, "web-01", "pve1", "scsi0")]), Does.Contain("web-01"));
        Assert.That(StorageEditRules.RemovalRefusal("nfs-vm", [new StorageUseDto { VmId = 7, Name = "lab", Node = "pve1", Drives = ["ide2"] }]), Does.Contain("lab"));
    }

    [Test]
    public void Names_WhenTwoVmsShareAName_ShouldCountEveryVm()
    {
        StorageUseDto[] uses = [Vm(104, "app", "pve1", "scsi0"), Vm(103, "db", "pve1", "scsi0"), Vm(101, "web", "pve1", "scsi0"), Vm(102, "web", "pve2", "scsi0")];

        Assert.That(StorageEditRules.Names(uses), Is.EqualTo("app, db et 2 autres"));
    }

    [Test]
    public void Disabled_ShouldKeepOnlyDisabledStoragesWithTheirScopeAndTarget()
    {
        Dictionary<string, string>[] configs =
        [
            new() { ["storage"] = "nas", ["type"] = "nfs", ["server"] = "10.0.0.5", ["export"] = "/vm", ["content"] = "images,iso" },
            new() { ["storage"] = "archives", ["type"] = "dir", ["path"] = "/mnt/archives", ["content"] = "backup", ["nodes"] = "pve2,pve1", ["disable"] = "1" },
            new() { ["storage"] = "old-nfs", ["type"] = "nfs", ["server"] = "10.0.0.9", ["export"] = "/old", ["content"] = "none", ["disable"] = "1" }
        ];

        var disabled = StorageEditRules.Disabled("labo", configs);

        Assert.Multiple(() =>
        {
            Assert.That(disabled.Select(d => d.Storage), Is.EqualTo(new[] { "archives", "old-nfs" }));
            Assert.That(disabled[0] is { Shared: false, Node: "pve2, pve1", Active: false, Content: "backup", Target: "/mnt/archives", DatacenterId: "labo" }, Is.True);
            Assert.That(disabled[1] is { Shared: true, Content: "", Target: "10.0.0.9:/old" }, Is.True);
        });
    }

    [Test]
    public void IsoSettingFollows_WhenAnotherDatacenterHasAStorageOfTheSameName_ShouldKeepTheSetting() =>
        Assert.That(StorageEditRules.IsoSettingFollows("iso-nfs", "iso-nfs", [["local", "iso-nfs"]]), Is.False);

    [Test]
    public void IsoSettingFollows_WhenOnlyThisDatacenterHasIt_ShouldResetTheSetting() =>
        Assert.That(StorageEditRules.IsoSettingFollows("iso-nfs", "iso-nfs", [["local"], []]), Is.True);

    [Test]
    public void IsoSettingFollows_WhenAnotherDatacenterIsUnreadable_ShouldKeepTheSetting() =>
        Assert.That(StorageEditRules.IsoSettingFollows("iso-nfs", "iso-nfs", [["local"], null]), Is.False);

    [Test]
    public void IsoSettingFollows_WhenTheSettingNamesAnotherStorage_ShouldKeepIt() =>
        Assert.That(StorageEditRules.IsoSettingFollows("cephfs", "iso-nfs", []), Is.False);

    [Test]
    public void Validate_WhenGlusterfsOrUnknownType_ShouldAcceptUnchangedContent()
    {
        var gluster = StorageEditRules.Read("gl", new Dictionary<string, string> { ["type"] = "glusterfs", ["server"] = "gl1", ["volume"] = "vol", ["content"] = "images,iso" }, _Cluster, []);
        var other = StorageEditRules.Read("zz", new Dictionary<string, string> { ["type"] = "futuretype", ["content"] = "images" }, _Cluster, []);

        Assert.That(StorageEditRules.Validate(gluster, Same(gluster) with { Enabled = false }), Is.Null);
        Assert.That(StorageEditRules.Validate(other, Same(other) with { Enabled = false }), Is.Null);
        Assert.That(FormOf(other, Same(other) with { Enabled = false }).ContainsKey("content"), Is.False, "un type sans liste garde son contenu tel quel");
    }
}
