using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>R9 qualification (V7A break): identity base retaken only on what the wilco step explains.</summary>
[TestFixture]
public sealed class QualifR9Tests
{
    private static readonly DateTimeOffset _Created = new(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);

    private static GuestIdentity Identity(string fingerprint, DateTimeOffset? created) => new("dc", 105, "web", created, fingerprint) { Kind = "qemu" };

    [Test]
    public void RebaselineExplained_WhenOnlyTheVmgenidChanged_ShouldRetake()
    {
        var before = Identity("uuid=a;vmgenid=g1;net0=AA", _Created);
        Assert.That(GuestIdentityRules.RebaselineExplained(before, Identity("uuid=a;vmgenid=g2;net0=AA", _Created)), Is.True, "rollback de wilco");
    }

    [Test]
    public void RebaselineExplained_WhenEveryMarkerDiffers_ShouldKeepTheBase()
    {
        var before = Identity("uuid=a;vmgenid=g1;net0=AA", _Created);
        var after = Identity("uuid=b;vmgenid=g2;net0=BB", _Created.AddDays(30));
        var confirmed = before with { Name = "web" };
        var now = new GuestObservation("web", "qemu", after.CreatedAt, after.Fingerprint, null);
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.RebaselineExplained(before, after), Is.False, "liste des tâches tournée : jamais une preuve");
            Assert.That(GuestIdentityRules.Judge(confirmed, now, false), Is.EqualTo(GuestIdentityVerdict.Different), "base gardée : refus");
        });
    }

    [TestCase("uuid=b;vmgenid=g1;net0=AA", true, TestName = "RebaselineExplained_WhenTheUuidChanged_ShouldKeepTheBase")]
    [TestCase("uuid=a;vmgenid=g1;net0=BB", true, TestName = "RebaselineExplained_WhenAMacChanged_ShouldKeepTheBase")]
    [TestCase("uuid=a;vmgenid=g1;net0=AA", false, TestName = "RebaselineExplained_WhenTheCreationVanished_ShouldKeepTheBase")]
    public void RebaselineExplained_WhenAStableMarkerIsNotExplained_ShouldKeepTheBase(string fingerprint, bool created)
    {
        var before = Identity("uuid=a;vmgenid=g1;net0=AA", _Created);
        Assert.That(GuestIdentityRules.RebaselineExplained(before, Identity(fingerprint, created ? _Created : null)), Is.False);
    }

    [Test]
    public void RebaselineExplained_WhenOnlyTheVmgenidIsInCommon_ShouldKeepTheBase() =>
        Assert.That(GuestIdentityRules.RebaselineExplained(Identity("vmgenid=g1", null), Identity("vmgenid=g2", null)), Is.False);

    [Test]
    public void RebaselineExplained_WhenNeitherSideHasMarkers_ShouldRetakeAndStayUnknown()
    {
        var before = Identity("", null);
        Assert.That(GuestIdentityRules.RebaselineExplained(before, Identity("", null)), Is.True);
        Assert.That(GuestIdentityRules.Judge(before, new GuestObservation("web", "qemu", null, "", null), false), Is.EqualTo(GuestIdentityVerdict.Unknown));
    }
}
