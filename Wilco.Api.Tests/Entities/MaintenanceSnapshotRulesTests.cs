using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Snapshots deleted before a move: only those the person saw.</summary>
[TestFixture]
public sealed class MaintenanceSnapshotRulesTests
{
    private static readonly Dictionary<int, IReadOnlyList<string>> _Seen = new() { [101] = ["avant-maj", "essai"] };

    [Test]
    public void MayDelete_WhenOneSnapshotWasNotSeen_ShouldKeepThemAllAndNameIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceSnapshotRules.MayDelete(true, 101, ["avant-maj"], _Seen), Is.True, "vus, dont un effacé depuis");
            Assert.That(MaintenanceSnapshotRules.MayDelete(true, 101, ["avant-maj", "nuit"], _Seen), Is.False);
            Assert.That(MaintenanceSnapshotRules.MayDelete(true, 102, ["avant-maj"], _Seen), Is.False, "une autre VM : rien n'a été montré d'elle");
            Assert.That(MaintenanceSnapshotRules.MayDelete(false, 101, ["avant-maj"], _Seen), Is.False, "pas demandé");
            Assert.That(MaintenanceSnapshotRules.MayDelete(true, 101, ["avant-maj"], null), Is.True, "rien à comparer");
            Assert.That(MaintenanceSnapshotRules.UnseenReason(true, 101, ["avant-maj", "nuit"], _Seen), Does.Contain("nuit").And.Not.Contain("avant-maj"));
            Assert.That(MaintenanceSnapshotRules.UnseenReason(true, 101, ["essai"], _Seen), Is.Null);
            Assert.That(MaintenanceSnapshotRules.UnseenReason(false, 101, ["nuit"], _Seen), Is.Null);
        });
    }

    [Test]
    public void With_WhenTheQuestionOfTheJobIsAnswered_ShouldAskForThisVmAloneWithTheNamesShown()
    {
        var request = MaintenanceSnapshotRules.With(new MaintenanceRequest { DeleteSnapshotVmIds = [102], SnapshotsSeen = _Seen }, 204, ["essai"]);

        Assert.Multiple(() =>
        {
            Assert.That(request.DeleteSnapshotVmIds, Is.EqualTo(new[] { 102, 204 }));
            Assert.That(request.SnapshotsSeen![204], Is.EqualTo(new[] { "essai" }));
            Assert.That(request.SnapshotsSeen[101], Is.EqualTo(_Seen[101]), "what was shown before stays");
            Assert.That(MaintenanceSnapshotRules.Asked(request.DeleteSnapshots, request.DeleteSnapshotVmIds, 204), Is.True);
            Assert.That(MaintenanceSnapshotRules.Asked(request.DeleteSnapshots, request.DeleteSnapshotVmIds, 101), Is.False, "never the snapshots of another VM");
        });
    }

    [Test]
    public void Seen_WhenAVmIsListedTwiceOrHasNone_ShouldKeepEachNameOnce()
    {
        var seen = MaintenanceSnapshotRules.Seen([(101, ["a"]), (102, []), (101, ["a", "b"])]);

        Assert.That(seen.Select(s => (s.Key, string.Join(",", s.Value))), Is.EqualTo(new[] { (101, "a,b") }));
    }
}
