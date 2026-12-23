using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Saving a shared wall by an account limited to some datacenters: what it does not see is not removed for the others.</summary>
[TestFixture]
public sealed class WallServiceTests
{
    private static WallBlockDto Block(int x, IReadOnlyList<int>? datacenters, string? title = null, WallBlockKind kind = WallBlockKind.Datacenters) =>
        new(kind, x, 0, 4, 4, datacenters, null, null, null) { Title = title };

    [Test]
    public void Save_WhenLimitedAccount_ShouldKeepBlocksOutOfScope()
    {
        var existing = new[] { Block(0, [1], "Visible"), Block(4, [2], "Secret"), Block(8, null, "Tous") };
        var seen = WallScope.Restrict(new WallDto(1, "principal", "Mur", true, null, false, existing, DateTimeOffset.UnixEpoch), new HashSet<int> { 1 }).Blocks;

        var saved = WallScope.Merge(existing, [.. seen, Block(12, [1], "Neuf")], new HashSet<int> { 1 });

        Assert.Multiple(() =>
        {
            Assert.That(saved.Select(b => b.Title), Is.EquivalentTo(new[] { "Visible", "Tous", "Neuf", "Secret" }), "le bloc réservé à un autre datacenter reste");
            Assert.That(saved.Single(b => b.Title == "Secret").DatacenterIds, Is.EqualTo(new[] { 2 }));
        });
    }

    [Test]
    public void Save_WhenLimitedAccountRemovesItsOwnBlock_ShouldRemoveOnlyThatOne()
    {
        var existing = new[] { Block(0, [1], "Visible"), Block(4, [2], "Secret") };

        var saved = WallScope.Merge(existing, [], new HashSet<int> { 1 });

        Assert.That(saved.Select(b => b.Title), Is.EqualTo(new[] { "Secret" }));
    }

    [Test]
    public void Save_WhenLimitedAccountSavesASharedBlock_ShouldKeepTheDatacentersItCouldNotSee()
    {
        var existing = new[] { Block(0, [1, 2, 3], "Partagé") };
        var seen = WallScope.Restrict(new WallDto(1, "principal", "Mur", true, null, false, existing, DateTimeOffset.UnixEpoch), new HashSet<int> { 1 }).Blocks;

        var saved = WallScope.Merge(existing, seen, new HashSet<int> { 1 });

        Assert.That(saved.Single().DatacenterIds, Is.EqualTo(new[] { 1, 2, 3 }), "les datacenters cachés du bloc partagé sont gardés");
    }

    [Test]
    public void Save_WhenHiddenBlocksSitBetweenVisibleOnes_ShouldKeepTheirPlaceInTheList()
    {
        var existing = new[] { Block(0, [1], "A"), Block(4, [2], "Caché"), Block(8, [1], "B") };

        var saved = WallScope.Merge(existing, [Block(8, [1], "B"), Block(0, [1], "A")], new HashSet<int> { 1 });

        Assert.That(saved.Select(b => b.Title), Is.EqualTo(new[] { "B", "Caché", "A" }), "le bloc caché garde son rang d'origine (borné à la liste), il ne tombe pas en bas de sa colonne");
    }

    [Test]
    public void Save_WhenLimitedAccountSendsBackAHiddenBlock_ShouldNotDuplicateIt()
    {
        var existing = new[] { Block(0, [1], "A"), Block(4, [2], "Caché") };

        var saved = WallScope.Merge(existing, [Block(0, [1], "A"), Block(4, [2], "Caché")], new HashSet<int> { 1 });

        Assert.That(saved.Select(b => b.Title), Is.EqualTo(new[] { "A", "Caché" }));
    }

    [Test]
    public void Save_WhenAccountSeesEverything_ShouldTakeTheBlocksAsSent()
    {
        var existing = new[] { Block(0, [1], "A"), Block(4, [2], "B") };
        var incoming = new[] { Block(0, [1], "A") };

        Assert.That(WallScope.Merge(existing, incoming, null), Is.SameAs(incoming));
    }

    [Test]
    public void Save_WhenLimitedAccountMovesItsBlockToAnotherDatacenter_ShouldNotBringBackTheOldIds()
    {
        var existing = new[] { Block(0, [1, 2], "Partagé") };

        var saved = WallScope.Merge(existing, [Block(0, [1], "Autre titre")], new HashSet<int> { 1 });

        Assert.That(saved.Single().DatacenterIds, Is.EqualTo(new[] { 1 }), "un bloc modifié par la personne n'est pas reconstitué");
    }

    [Test]
    public void Save_WhenLimitedAccountSavesAgainWhatItWasGiven_ShouldNeverDuplicateHiddenBlocks()
    {
        var existing = new[] { Block(0, [2], "Secret"), Block(4, [1], "Visible"), Block(8, [3], "Autre secret") };
        var visible = new HashSet<int> { 1 };

        var once = WallScope.Merge(existing, WallScope.Restrict(new WallDto(1, "p", "M", true, null, false, existing, DateTimeOffset.UnixEpoch), visible).Blocks, visible);
        var twice = WallScope.Merge(once, [.. once], visible);

        Assert.Multiple(() =>
        {
            Assert.That(once.Select(b => b.Title), Is.EqualTo(new[] { "Secret", "Visible", "Autre secret" }), "chaque bloc caché reprend sa place d'origine");
            Assert.That(twice.Select(b => b.Title), Is.EqualTo(new[] { "Secret", "Visible", "Autre secret" }), "jamais de doublon, même si la personne renvoie un bloc caché");
        });
    }
}
