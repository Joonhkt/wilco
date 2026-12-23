using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"By" column of snapshots: the author read from the audit (pure core).</summary>
[TestFixture]
public sealed class SnapshotAuthorRulesTests
{
    private static readonly DateTimeOffset _Noon = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AuthorOf_WhenCreatedInWilco_ShouldReturnThePerson()
    {
        var by = SnapshotAuthorRules.AuthorOf("avant-maj", _Noon, [new("snapshot « avant-maj », sans la RAM", "alice@example.com", _Noon.AddSeconds(-1))]);

        Assert.That(by, Is.EqualTo("alice@example.com"));
    }

    [Test]
    public void AuthorOf_WhenTakenOutsideWilco_ShouldReturnNull()
    {
        var by = SnapshotAuthorRules.AuthorOf("a", _Noon, [new("snapshot « b », sans la RAM", "alice@example.com", _Noon)]);

        Assert.That(by, Is.Null);
    }

    [Test]
    public void AuthorOf_WhenSameNameRecreatedLater_ShouldKeepTheOneBeforeTheSnapshotDate()
    {
        // "a" taken by Alex at 12 h, deleted, taken again by Zoé at 14 h: the 14 h snapshot is Zoé's.
        var creations = new SnapshotCreationEntry[]
        {
            new("snapshot « a », sans la RAM", "bob@example.com", _Noon),
            new("snapshot « a », sans la RAM", "alice@example.com", _Noon.AddHours(2))
        };

        Assert.Multiple(() =>
        {
            Assert.That(SnapshotAuthorRules.AuthorOf("a", _Noon.AddSeconds(1), creations), Is.EqualTo("bob@example.com"));
            Assert.That(SnapshotAuthorRules.AuthorOf("a", _Noon.AddHours(2).AddSeconds(1), creations), Is.EqualTo("alice@example.com"));
        });
    }

    [Test]
    public void NameOf_WhenDetailHasNoSnapshot_ShouldReturnNull() =>
        Assert.That(SnapshotAuthorRules.NameOf("autre chose"), Is.Null);
}
