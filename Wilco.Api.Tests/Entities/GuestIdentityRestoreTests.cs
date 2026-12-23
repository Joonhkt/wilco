using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>A VM or container restored under the same number (name and MAC kept) is never "the same" as the one confirmed before.</summary>
[TestFixture]
public sealed class GuestIdentityRestoreTests
{
    private static GuestObservation Seen(Dictionary<string, string> config, DateTimeOffset? created = null) =>
        new(config.GetValueOrDefault("name") ?? config.GetValueOrDefault("hostname"), GuestIdentityRules.Kind(config), created, GuestIdentityRules.Fingerprint(config),
            GuestIdentityRules.Digest(config));

    [Test]
    public void Judge_WhenCtRestoredFromBackupUnderSameId_ShouldBeDifferent()
    {
        var conf = new Dictionary<string, string> { ["hostname"] = "web01", ["net0"] = "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:AA:BB:01,ip=dhcp", ["digest"] = "aaa" };
        var restored = new Dictionary<string, string>(conf) { ["digest"] = "bbb" };
        // pct restore keeps name and MAC: the vzrestore task that appeared since the confirmation and the rewritten configuration give it away.
        var confirmed = new GuestIdentity("dc", 120, "web01", null, GuestIdentityRules.Fingerprint(conf)) { Digest = GuestIdentityRules.Digest(conf), Tasks = [] };
        var replaced = GuestIdentityRules.ReplacedSince(confirmed.Tasks, ["UPID:pve1:00000001:00000002:6B000000:vzrestore:120:root@pam:"]);

        Assert.That(GuestIdentityRules.Judge(confirmed, Seen(restored), replaced), Is.EqualTo(GuestIdentityVerdict.Different));
    }

    [Test]
    public void Judge_WhenCtUnchanged_ShouldBeSame()
    {
        var conf = new Dictionary<string, string> { ["hostname"] = "web01", ["net0"] = "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:AA:BB:01,ip=dhcp", ["digest"] = "aaa" };
        var confirmed = new GuestIdentity("dc", 120, "web01", null, GuestIdentityRules.Fingerprint(conf)) { Digest = GuestIdentityRules.Digest(conf), Tasks = [] };

        Assert.That(GuestIdentityRules.Judge(confirmed, Seen(conf), false), Is.EqualTo(GuestIdentityVerdict.Same));
    }

    [Test]
    public void Judge_WhenVmRestoredKeepsItsCreationButGetsANewVmgenid_ShouldBeDifferent()
    {
        var created = new DateTimeOffset(2026, 1, 5, 8, 0, 0, TimeSpan.Zero);
        var conf = new Dictionary<string, string>
        {
            ["name"] = "db", ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0", ["vmgenid"] = "11111111-2222-3333-4444-555555555555"
        };
        var restored = new Dictionary<string, string>(conf) { ["vmgenid"] = "99999999-2222-3333-4444-555555555555" };
        var confirmed = new GuestIdentity("dc", 140, "db", created, GuestIdentityRules.Fingerprint(conf));

        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Judge(confirmed, Seen(restored, created), false), Is.EqualTo(GuestIdentityVerdict.Different));
            Assert.That(GuestIdentityRules.Judge(confirmed, Seen(conf, created), false), Is.EqualTo(GuestIdentityVerdict.Same));
        });
    }

    [Test]
    public void Judge_WhenConfirmedBeforeVmgenidWasRead_ShouldStillDecideOnCommonParts()
    {
        var created = new DateTimeOffset(2026, 1, 5, 8, 0, 0, TimeSpan.Zero);
        var confirmed = new GuestIdentity("dc", 140, "db", created, "net0=BC:24:11:00:00:01");
        var now = Seen(new Dictionary<string, string> { ["name"] = "db", ["net0"] = "virtio=BC:24:11:00:00:01", ["vmgenid"] = "1111" }, created);

        Assert.That(GuestIdentityRules.Judge(confirmed, now, false), Is.EqualTo(GuestIdentityVerdict.Same), "identité gardée par un ancien job");
    }
}
