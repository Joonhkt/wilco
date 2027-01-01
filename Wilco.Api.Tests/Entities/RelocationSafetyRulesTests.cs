using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class RelocationSafetyRulesTests
{
    private const string Uuid = "uuid=5f0b2c1e-0000-4000-8000-000000000001";
    private const string OtherUuid = "uuid=5f0b2c1e-0000-4000-8000-000000000002";
    private const string Mac = "BC:24:11:00:00:01";

    [TestCase("vm:vm-101-disk-1,backup=0", ExpectedResult = "scsi1")]
    [TestCase("vm:vm-101-disk-1,backup=no", ExpectedResult = "scsi1")]
    [TestCase("vm:vm-101-disk-1,backup=1", ExpectedResult = "")]
    [TestCase("vm:vm-101-disk-1", ExpectedResult = "")]
    [TestCase("nas:iso/debian.iso,media=cdrom,backup=0", ExpectedResult = "")]
    public string LeftByBackup_WhenVm_ShouldNameTheExcludedDisks(string value) =>
        string.Join(',', RelocationSafetyRules.LeftByBackup(GuestType.Qemu, new Dictionary<string, string> { ["scsi0"] = "vm:vm-101-disk-0", ["scsi1"] = value }));

    [Test]
    public void LeftByBackup_WhenADiskIsDetached_ShouldNameIt() =>
        Assert.That(RelocationSafetyRules.LeftByBackup(GuestType.Qemu, new Dictionary<string, string> { ["unused0"] = "vm:vm-101-disk-3" }), Is.EqualTo(new[] { "unused0" }));

    [TestCase("vm:vm-101-disk-1,mp=/data", ExpectedResult = "mp0")]
    [TestCase("/srv/data,mp=/data", ExpectedResult = "mp0")]
    [TestCase("vm:vm-101-disk-1,mp=/data,backup=1", ExpectedResult = "")]
    public string LeftByBackup_WhenContainer_ShouldNameTheMountPoints(string value) =>
        string.Join(',', RelocationSafetyRules.LeftByBackup(GuestType.Lxc, new Dictionary<string, string> { ["rootfs"] = "vm:vm-101-disk-0", ["mp0"] = value }));

    [Test]
    public void PendingLeft_WhenChangesWaitForTheNextStart_ShouldNameThoseOfAVmOnly()
    {
        var running = new Dictionary<string, string> { ["memory"] = "2048", ["cores"] = "2", ["args"] = "-a", ["digest"] = "1" };
        var next = new Dictionary<string, string> { ["memory"] = "4096", ["cores"] = "2", ["balloon"] = "0", ["digest"] = "2" };

        Assert.That(RelocationSafetyRules.PendingLeft(GuestType.Qemu, next, running), Is.EqualTo(new[] { "args", "balloon", "memory" }));
        Assert.That(RelocationSafetyRules.PendingLeft(GuestType.Lxc, next, running), Is.Empty, "stopped first: its next values leave");
        Assert.That(RelocationSafetyRules.PendingLeft(GuestType.Qemu, running, running), Is.Empty);
    }

    // Direct link, VM: what qemu-server only lets root@pam set, then its neighbours that a token may set.
    [TestCase("args", "-device foo", ExpectedResult = "args")]
    [TestCase("hookscript", "local:snippets/a.pl", ExpectedResult = "hookscript")]
    [TestCase("affinity", "0-3", ExpectedResult = "affinity")]
    [TestCase("amd-sev", "type=std", ExpectedResult = "amd-sev")]
    [TestCase("intel-tdx", "type=tdx", ExpectedResult = "intel-tdx")]
    [TestCase("arch", "aarch64", ExpectedResult = "arch")]
    [TestCase("hugepages", "2", ExpectedResult = "hugepages")]
    [TestCase("keephugepages", "1", ExpectedResult = "keephugepages")]
    [TestCase("ivshmem", "size=32", ExpectedResult = "ivshmem")]
    [TestCase("spice_enhancements", "foldersharing=1", ExpectedResult = "spice_enhancements")]
    [TestCase("parallel0", "/dev/parport0", ExpectedResult = "parallel0")]
    [TestCase("serial0", "/dev/ttyS0", ExpectedResult = "serial0")]
    [TestCase("scsi1", "/dev/disk/by-id/ata-1,size=8G", ExpectedResult = "scsi1")]
    [TestCase("ide2", "/srv/debian.iso,media=cdrom", ExpectedResult = "ide2")]
    [TestCase("serial0", "socket", ExpectedResult = "")]
    [TestCase("scsi1", "vm:vm-101-disk-1,size=8G", ExpectedResult = "")]
    [TestCase("ide2", "vm:vm-101-cloudinit,media=cdrom", ExpectedResult = "")]
    [TestCase("ide2", "none,media=cdrom", ExpectedResult = "")]
    [TestCase("ide2", "nas:iso/debian.iso,media=cdrom", ExpectedResult = "")]
    [TestCase("virtiofs0", "dirid=share", ExpectedResult = "")]
    [TestCase("cicustom", "user=nas:snippets/u.yaml", ExpectedResult = "")]
    [TestCase("rng0", "source=/dev/urandom", ExpectedResult = "")]
    [TestCase("startup", "order=1", ExpectedResult = "")]
    [TestCase("numa0", "cpus=0-1,memory=1024", ExpectedResult = "")]
    [TestCase("vmgenid", "5f0b2c1e-0000-4000-8000-000000000001", ExpectedResult = "")]
    public string RootOnly_WhenVmByTheDirectLink_ShouldNameTheOption(string key, string value) => Root(GuestType.Qemu, false, (key, value));

    [TestCase("args", "-device foo")]
    [TestCase("hookscript", "local:snippets/a.pl")]
    [TestCase("serial0", "/dev/ttyS0")]
    [TestCase("scsi1", "/dev/disk/by-id/ata-1,size=8G")]
    public void RootOnly_WhenVmRestored_ShouldAcceptWhatTheRestoreAccepts(string key, string value) =>
        Assert.That(Root(GuestType.Qemu, true, (key, value)), Is.Empty);

    [TestCase("hookscript", "local:snippets/a.pl", "1", ExpectedResult = "hookscript|")]
    [TestCase("dev0", "/dev/dri/renderD128", "1", ExpectedResult = "dev0|")]
    [TestCase("features", "nesting=1,keyctl=1", "1", ExpectedResult = "features|")]
    [TestCase("features", "mount=nfs", "1", ExpectedResult = "features|")]
    [TestCase("features", "nesting=1", "0", ExpectedResult = "features|")]
    [TestCase("features", "nesting=1", "1", ExpectedResult = "|")]
    [TestCase("mp0", "/srv/data,mp=/data", "1", ExpectedResult = "mp0|mp0")]
    [TestCase("mp0", "vm:vm-101-disk-1,mp=/data", "1", ExpectedResult = "|")]
    [TestCase("lxc.*", "", "1", ExpectedResult = "lxc.*|lxc.*")]
    [TestCase("hostname", "web", "0", ExpectedResult = "|")]
    public string RootOnly_WhenContainer_ShouldNameTheOptionOfEachPath(string key, string value, string unprivileged) =>
        Root(GuestType.Lxc, false, (key, value), ("unprivileged", unprivileged)) + "|" + Root(GuestType.Lxc, true, (key, value), ("unprivileged", unprivileged));

    private static string Root(GuestType type, bool byPbs, params (string Key, string Value)[] options) =>
        string.Join(',', RelocationSafetyRules.RootOnly(type,
            options.Append((Key: type == GuestType.Lxc ? "rootfs" : "scsi0", Value: "vm:vm-101-disk-0")).ToDictionary(o => o.Key, o => o.Value), byPbs));

    [Test]
    public void MissingOnArrival_WhenDisksDiffer_ShouldNameThoseMissingOrSmaller()
    {
        GuestDisk[] source =
        [
            Disk("scsi0", 32), Disk("scsi1", 10), Disk("scsi2", 10), Disk("efidisk0", 4) with { IsEfiOrTpm = true }, Disk("ide2", null) with { IsCdrom = true },
            Disk("ide0", 4) with { IsCloudInit = true }, Disk("unused0", null) with { IsUnused = true }
        ];
        GuestDisk[] arrived = [Disk("scsi0", 32), Disk("scsi2", 8), Disk("efidisk0", 1) with { IsEfiOrTpm = true }];

        Assert.That(RelocationSafetyRules.MissingOnArrival(source, arrived), Is.EqualTo(new[] { "scsi1", "scsi2" }));
    }

    [TestCase(Uuid, Mac, Uuid, Mac, ExpectedResult = true)]
    [TestCase(Uuid, Mac, Uuid, null, ExpectedResult = true)]
    [TestCase(null, Mac, null, "bc:24:11:00:00:01", ExpectedResult = true)]
    [TestCase(Uuid, Mac, OtherUuid, Mac, ExpectedResult = false)]
    [TestCase(Uuid, Mac, null, Mac, ExpectedResult = false)]
    [TestCase(Uuid, Mac, Uuid, "BC:24:11:00:00:02", ExpectedResult = false)]
    [TestCase(null, Mac, null, null, ExpectedResult = false)]
    [TestCase(null, null, null, null, ExpectedResult = false)]
    public bool SameMachine_ShouldRefuseTheSlightestDoubt(string? smbiosA, string? macA, string? smbiosB, string? macB) =>
        RelocationSafetyRules.SameMachine(smbiosA, [macA], smbiosB, [macB]);

    private static GuestDisk Disk(string key, long? size) => new() { Key = key, Storage = "vm", Volume = "vm-101-" + key, SizeBytes = size };
}
