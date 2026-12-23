using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Privileged ↔ unprivileged conversion: all refusals before the first action, the name of the original, verification of the
///     new container (each difference).
/// </summary>
[TestFixture]
public sealed class ContainerConversionRulesTests
{
    private static GuestDisk Root(string storage = "local-lvm") => new() { Key = "rootfs", Storage = storage, Volume = "vm-141-disk-0", SizeBytes = 8L << 30 };

    private static GuestDisk Mount(string key = "mp0", string storage = "local-lvm", bool backup = true, bool bind = false) =>
        new() { Key = key, Storage = bind ? null : storage, Volume = bind ? "/srv/host" : "vm-141-disk-1", MountPath = "/srv/data", MountBackup = backup, IsBind = bind };

    private static string? Refusal(GuestType type = GuestType.Lxc, bool template = false, bool prot = false, bool ha = false, bool snaps = false, params GuestDisk[] disks) =>
        ConversionRules.Refusal(type, template, prot, ha, snaps, disks.Length == 0 ? [Root()] : disks, "ct-proxy");

    [Test]
    public void Refusal_WhenTheContainerIsPlain_ShouldAllow() => Assert.That(Refusal(), Is.Null);

    [Test]
    public void Refusal_WhenAMountIsSavedOnTheSameStorage_ShouldAllow() => Assert.That(Refusal(disks: [Root(), Mount()]), Is.Null);

    [Test]
    public void Refusal_ForAVmATemplateAProtectedHaOrSnapshotsGuest_ShouldRefuseEachWithItsOwnReason()
    {
        var reasons = new[]
        {
            Refusal(GuestType.Qemu), Refusal(template: true), Refusal(prot: true), Refusal(ha: true), Refusal(snaps: true)
        };

        Assert.Multiple(() =>
        {
            Assert.That(reasons, Has.All.Not.Null);
            Assert.That(reasons.Distinct().Count(), Is.EqualTo(4), "VM et modèle : même raison ; les trois autres : une raison chacune");
        });
    }

    [Test]
    public void Refusal_WhenAMountIsNotInTheBackups_ShouldRefuseBecauseItsDataWouldNotFollow() =>
        Assert.That(Refusal(disks: [Root(), Mount(backup: false)]), Does.Contain("mp0").And.Contain("/srv/data"));

    [Test]
    public void Refusal_WhenAMountIsAHostFolder_ShouldRefuse() =>
        Assert.That(Refusal(disks: [Root(), Mount(bind: true)]), Does.Contain("mp0"));

    [Test]
    public void Refusal_WhenAMountIsOnAnotherStorage_ShouldRefuseBecauseTheRestorePutsEverythingInOnePlace() =>
        Assert.That(Refusal(disks: [Root(), Mount(storage: "nas-ct")]), Does.Contain("nas-ct"));

    [TestCase(true, "0")]
    [TestCase(false, "1")]
    public void TargetFlag_ShouldBeTheInverseOfTheCurrentOne(bool unprivileged, string expected) => Assert.That(ConversionRules.TargetFlag(unprivileged), Is.EqualTo(expected));

    [Test]
    public void OldName_ShouldAddTheSuffixAndStayAHostName()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ConversionRules.OldName("ct-proxy"), Is.EqualTo("ct-proxy-ancien"));
            var longName = ConversionRules.OldName(new string('a', 63));
            Assert.That(longName, Has.Length.LessThanOrEqualTo(63));
            Assert.That(longName, Does.EndWith("-ancien"));
        });
    }

    private static Dictionary<string, string> Original() => new()
    {
        ["hostname"] = "ct-proxy", ["memory"] = "512", ["rootfs"] = "local-lvm:vm-141-disk-0,size=8G", ["net0"] = "name=eth0,bridge=vmbr0", ["mp0"] = "local-lvm:vm-141-disk-1,mp=/srv/data,size=1G"
    };

    [Test]
    public void Mismatch_WhenTheRestoredContainerIsRight_ShouldBeNull()
    {
        var restored = Original();
        restored["unprivileged"] = "1";

        Assert.That(ConversionRules.Mismatch(Original(), restored, "1"), Is.Null);
    }

    [Test]
    public void Mismatch_WhenTheModeDidNotChange_ShouldSayIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ConversionRules.Mismatch(Original(), Original(), "1"), Is.EqualTo("le mode privilégié n'a pas changé"), "voulu non privilégié, resté privilégié");
            var toPrivileged = Original();
            toPrivileged["unprivileged"] = "1";
            Assert.That(ConversionRules.Mismatch(toPrivileged, toPrivileged, "0"), Is.EqualTo("le mode privilégié n'a pas changé"), "voulu privilégié, resté non privilégié");
        });
    }

    [Test]
    public void Mismatch_WhenTheRestoreLostSomething_ShouldNameEachGap()
    {
        string? Check(Action<Dictionary<string, string>> change)
        {
            var restored = Original();
            restored["unprivileged"] = "1";
            change(restored);
            return ConversionRules.Mismatch(Original(), restored, "1");
        }

        var gaps = new[]
        {
            Check(r => r["hostname"] = "autre"), Check(r => r.Remove("rootfs")), Check(r => r.Remove("net0")), Check(r => r.Remove("mp0")), Check(r => r["memory"] = "1024")
        };

        Assert.Multiple(() =>
        {
            Assert.That(gaps, Has.All.Not.Null);
            Assert.That(gaps.Distinct().Count(), Is.EqualTo(4), "nom, disque, cartes ou montages, mémoire");
        });
    }
}
