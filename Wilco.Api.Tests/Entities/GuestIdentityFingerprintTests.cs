using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Identity without a creation date (container, VM of an old Proxmox): fingerprint, refusal for lack of anything to compare.</summary>
[TestFixture]
public sealed class GuestIdentityFingerprintTests
{
    private static readonly GuestIdentity _NoCtime = new("dc", 120, "web01", null);

    private static GuestIdentityVerdict Verdict(GuestIdentity confirmed, string? name, DateTimeOffset? created, string? fingerprint = null) =>
        GuestIdentityRules.Judge(confirmed, new GuestObservation(name, null, created, fingerprint, null), false);

    [Test]
    public void Judge_WhenConfirmedHasNoCtimeAndTheGuestNowHasOne_ShouldBeDifferent() =>
        Assert.That(Verdict(_NoCtime with { Fingerprint = "uuid=a" }, "web01", DateTimeOffset.FromUnixTimeSeconds(1_795_000_000), "uuid=a"),
            Is.EqualTo(GuestIdentityVerdict.Different));

    [Test]
    public void Judge_WhenNoCtimeAndNoFingerprint_ShouldBeUnknownAndRefusedWithoutAFreshConfirmation() =>
        Assert.Multiple(() =>
        {
            Assert.That(Verdict(_NoCtime, "web01", null), Is.EqualTo(GuestIdentityVerdict.Unknown));
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, _NoCtime, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(120), false), Is.False,
                "heure de confirmation inconnue : jamais de fenêtre");
        });

    [Test]
    public void Judge_WhenAnotherContainerWithTheSameNameHasAnotherMac_ShouldBeDifferent() =>
        Assert.That(Verdict(_NoCtime with { Fingerprint = "net0=BC:24:11:00:00:01" }, "web01", null, "net0=BC:24:11:00:00:02"),
            Is.EqualTo(GuestIdentityVerdict.Different));

    [Test]
    public void Fingerprint_WhenContainerConfig_ShouldKeepTheMacsOnly()
    {
        var config = new Dictionary<string, string>
        {
            ["hostname"] = "web01", ["net0"] = "name=eth0,bridge=vmbr0,hwaddr=bc:24:11:aa:bb:cc,ip=dhcp", ["rootfs"] = "local-lvm:vm-120-disk-0,size=8G", ["digest"] = "abc"
        };
        // The configuration version is never an identity marker (only "changed since", GuestIdentity.Digest).
        Assert.That(GuestIdentityRules.Fingerprint(config), Is.EqualTo("net0=BC:24:11:AA:BB:CC"));
    }

    [Test]
    public void Fingerprint_WhenVmConfig_ShouldKeepTheSmbiosUuidAndMacs() =>
        Assert.That(GuestIdentityRules.Fingerprint(new Dictionary<string, string>
        {
            ["name"] = "web01", ["smbios1"] = "uuid=6F1A2B3C-0000-4000-8000-000000000001", ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0"
        }), Is.EqualTo("net0=BC:24:11:00:00:01;uuid=6f1a2b3c-0000-4000-8000-000000000001"));

    [Test]
    public void Fingerprint_WhenNothingStable_ShouldBeNullEvenWithADigestOrVolumes() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Fingerprint(new Dictionary<string, string> { ["hostname"] = "x", ["digest"] = "d1", ["rootfs"] = "local-lvm:vm-120-disk-0" }), Is.Null);
            Assert.That(GuestIdentityRules.Fingerprint(new Dictionary<string, string> { ["hostname"] = "x" }), Is.Null);
        });
}
