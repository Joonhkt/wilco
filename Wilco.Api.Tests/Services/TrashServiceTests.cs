using System.Text.Json;
using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Recycle bin: what each account sees, restores and erases follows the object's page.</summary>
[TestFixture]
public sealed class TrashServiceTests
{
    private static string Snapshot(string owner, bool main = false) =>
        JsonSerializer.Serialize(new WallTrashSnapshot { Wall = new WallRow { Name = "noc", Title = "Salle", CreatedById = owner, IsMain = main } }, TrashBin.Json);

    [Test]
    public void Walls_WhenLimitedAccount_ShouldOnlySeeOwnWalls()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TrashService.SeesWall(TrashKinds.Wall, Snapshot("alice"), "alice", true), Is.True, "son propre mur");
            Assert.That(TrashService.SeesWall(TrashKinds.Wall, Snapshot("alice"), "pat", true), Is.False, "le mur d'un autre reste caché");
            Assert.That(TrashService.SeesWall(TrashKinds.Wall, Snapshot(""), "pat", true), Is.False, "auteur inconnu : caché");
            Assert.That(TrashService.SeesWall(TrashKinds.Wall, Snapshot("alice"), "pat", false), Is.True, "qui lit tout voit tout");
            Assert.That(TrashService.SeesWall(TrashKinds.Wall, "pas du json", "pat", true), Is.False, "instantané illisible : rien montré à un compte limité");
            Assert.That(TrashService.SeesWall(TrashKinds.Theme, "", "pat", true), Is.True, "les autres types n'ont pas de propriétaire");
        });
    }
}
