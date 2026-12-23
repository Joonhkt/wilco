using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>R10 qualification (V8A break): snapshot rollback judged on the snapshot configuration, unmarked replaceable cloud template.</summary>
[TestFixture]
public sealed class QualifR10Tests
{
    private static readonly DateTimeOffset _Created = new(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);

    private static GuestIdentity Identity(string fingerprint, DateTimeOffset? created) => new("dc", 105, "web", created, fingerprint) { Kind = "qemu" };

    [Test]
    public void RebaselineAfterRollback_WhenTheNicWasReplacedSinceTheSnapshot_ShouldRetakeOnTheSnapshotMarkers()
    {
        var before = Identity("uuid=a;vmgenid=g1;net0=BB", _Created);
        var snapshot = Identity("uuid=a;vmgenid=g0;net0=AA", _Created);
        var after = Identity("uuid=a;vmgenid=g2;net0=AA", _Created);
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.RebaselineExplained(before, after), Is.False, "règle simple : MAC changée");
            Assert.That(GuestIdentityRules.RebaselineAfterRollback(before, snapshot, after), Is.True, "MAC du snapshot remise par le retour");
            Assert.That(GuestIdentityRules.RebaselineAfterRollback(before, null, after), Is.False, "snapshot illisible : règle simple");
        });
    }

    [Test]
    public void RebaselineAfterRollback_WhenAnotherMachineIsUnderTheNumber_ShouldKeepTheBase()
    {
        var before = Identity("uuid=a;vmgenid=g1;net0=BB", _Created);
        var snapshot = Identity("uuid=a;vmgenid=g0;net0=AA", _Created);
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.RebaselineAfterRollback(before, snapshot, Identity("uuid=z;vmgenid=g9;net0=CC", _Created.AddDays(3))), Is.False,
                "VM recréée sous le n°");
            Assert.That(GuestIdentityRules.RebaselineAfterRollback(before, Identity("uuid=z;net0=CC", _Created.AddDays(3)), Identity("uuid=z;net0=CC", _Created.AddDays(3))),
                Is.False, "snapshot d'une autre création que la machine confirmée");
            Assert.That(GuestIdentityRules.RebaselineAfterRollback(before, Identity("", null), Identity("", null)), Is.False, "snapshot sans repère");
        });
    }

    [TestCase(null, true)]
    [TestCase("Notes de l'équipe", true)]
    [TestCase("wilco-modele=debian-13;image=2026-09-01", true)]
    [TestCase("wilco-modele=debian-12;image=2026-09-01", false)]
    public void Replaceable_WhenTheDescriptionIsRead_ShouldOnlyRefuseAnotherImageMark(string? description, bool expected) =>
        Assert.That(CloudModelRules.Replaceable(description, "tpl-debian-13", CloudImages.Find("debian-13")!), Is.EqualTo(expected));
}
