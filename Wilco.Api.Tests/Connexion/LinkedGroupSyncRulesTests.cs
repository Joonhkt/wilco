using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connexion;

/// <summary>
///     Re-read of linked groups (a person added to the infra group): a person who has already signed in follows the members read in Graph,
///     added as well as removed, without signing in again; a group that was not read never removes anything.
/// </summary>
[TestFixture]
public sealed class LinkedGroupSyncRulesTests
{
    private const string Infra = "11111111-1111-1111-1111-111111111111";
    private const string Support = "22222222-2222-2222-2222-222222222222";
    private const string Other = "33333333-3333-3333-3333-333333333333";

    private static LinkedGroupSyncGroup Group(string key, string name, params string[] members) => new(key, name, members.ToHashSet(StringComparer.Ordinal));

    [Test]
    public void Diff_WhenAPersonWasAddedToALinkedGroupAfterSignIn_ShouldAddTheGroup()
    {
        var lea = new LinkedGroupSyncPerson("b-oid", [Other], ["Tous"]);

        var change = LinkedGroupSyncRules.Diff([lea], [Group(Infra, "Infra", "b-oid")]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(change.PersonId, Is.EqualTo("b-oid"));
            Assert.That(change.GroupKeys, Is.EqualTo(new[] { Other, Infra }));
            Assert.That(change.GroupNames, Is.EqualTo(new[] { "Tous", "Infra" }), "clés et noms dans le même ordre");
            Assert.That(change.Added, Is.EqualTo(new[] { Infra }));
            Assert.That(change.Removed, Is.Empty);
        });
    }

    [Test]
    public void Diff_WhenAPersonLeftALinkedGroup_ShouldRemoveItButKeepTheUnlinkedGroups()
    {
        var parti = new LinkedGroupSyncPerson("p-oid", [Other, Infra.ToUpperInvariant()], ["Tous", "Infra"]);

        var change = LinkedGroupSyncRules.Diff([parti], [Group(Infra, "Infra", "x-oid")]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(change.GroupKeys, Is.EqualTo(new[] { Other }), "clé ancienne en majuscules comparée sans la casse");
            Assert.That(change.GroupNames, Is.EqualTo(new[] { "Tous" }));
            Assert.That(change.Removed, Is.EqualTo(new[] { Infra }));
        });
    }

    [Test]
    public void Diff_WhenTheGroupCouldNotBeRead_ShouldNeverRemoveNorAdd()
    {
        var people = new[] { new LinkedGroupSyncPerson("a", [Infra], ["Infra"]), new LinkedGroupSyncPerson("b", [], []) };

        var changes = LinkedGroupSyncRules.Diff(people, [new LinkedGroupSyncGroup(Infra, "Infra", null)]);

        Assert.That(changes, Is.Empty, "permission absente ou Entra injoignable : rien ne bouge");
    }

    [Test]
    public void Diff_WhenNothingChanged_ShouldReturnNoChange()
    {
        var people = new[] { new LinkedGroupSyncPerson("a", [Infra], ["Infra"]), new LinkedGroupSyncPerson("b", [Other], ["Tous"]) };

        Assert.That(LinkedGroupSyncRules.Diff(people, [Group(Infra, "Infra", "a")]), Is.Empty);
    }

    [Test]
    public void Diff_WhenTheSignInWasAnOverageWithoutGraph_ShouldGiveTheLinkedGroupsFromTheMembersRead()
    {
        // More than 200 groups and Graph unreadable at sign-in: no group kept; the per-group re-read does not depend on this overage.
        var many = new LinkedGroupSyncPerson("m-oid", [], []);

        var change = LinkedGroupSyncRules.Diff([many], [Group(Infra, "Infra", "m-oid"), Group(Support, "Support", "m-oid")]).Single();

        Assert.That(change.Added, Is.EqualTo(new[] { Infra, Support }));
    }

    [Test]
    public void Diff_WhenOneGroupIsReadAndAnotherIsNot_ShouldOnlyTouchTheReadOne()
    {
        var person = new LinkedGroupSyncPerson("a", [Support], ["Support"]);

        var changes = LinkedGroupSyncRules.Diff([person], [Group(Infra, "Infra", "a"), new LinkedGroupSyncGroup(Support, "Support", null)]);

        Assert.That(changes.Single().GroupKeys, Is.EqualTo(new[] { Support, Infra }), "Support non lu : gardé");
    }

    [Test]
    public void MemberIds_WhenGraphReturnsMixedCase_ShouldMatchThePrincipalOfAnEntraPerson()
    {
        var ids = LinkedGroupSyncRules.MemberIds([new GraphUser(" ABC-Def ", "Karim Benali", null, "b@x"), new GraphUser("", "vide", null, "v@x")]);

        Assert.That(ids, Is.EquivalentTo(new[] { "abc-def" }));
    }
}
