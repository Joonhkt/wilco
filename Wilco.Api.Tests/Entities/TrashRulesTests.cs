using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Trash: days left, restore names and rights per type (pure core).</summary>
[TestFixture]
public sealed class TrashRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 12, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public void DaysLeft_WhenDeletedNowOrLongAgo_ShouldCountWholeDaysAndNeverGoNegative() =>
        Assert.Multiple(() =>
        {
            Assert.That(TrashRules.DaysLeft(_Now, _Now, 30), Is.EqualTo(30));
            Assert.That(TrashRules.DaysLeft(_Now.AddDays(-29).AddHours(-1), _Now, 30), Is.EqualTo(1), "moins d'un jour : encore 1");
            Assert.That(TrashRules.DaysLeft(_Now.AddDays(-31), _Now, 30), Is.Zero);
            Assert.That(TrashRules.DaysLeft(_Now, _Now, 0), Is.EqualTo(1), "durée réglée à 0 : un jour au moins");
        });

    [Test]
    public void ExpiryCutoff_WhenRetentionIs30Days_ShouldBe30DaysAgo() =>
        Assert.That(TrashRules.ExpiryCutoff(_Now, 30), Is.EqualTo(_Now.AddDays(-30)));

    [Test]
    public void RestoredSlug_WhenNameIsTaken_ShouldAddRestaureThenANumberWithinTheLimit() =>
        Assert.Multiple(() =>
        {
            Assert.That(TrashRules.RestoredSlug("noc", ["autre"], 40), Is.EqualTo("noc"), "nom libre : gardé");
            Assert.That(TrashRules.RestoredSlug("noc", ["noc"], 40), Is.EqualTo("noc-restaure"));
            Assert.That(TrashRules.RestoredSlug("noc", ["noc", "noc-restaure"], 40), Is.EqualTo("noc-restaure-2"));
            var longName = new string('a', 40);
            var restored = TrashRules.RestoredSlug(longName, [longName], 40);
            Assert.That(restored, Has.Length.LessThanOrEqualTo(40).And.EndWith("-restaure"));
        });

    [Test]
    public void RestoredLabel_WhenNameIsTakenWithAnotherCase_ShouldAddRestauré() =>
        Assert.Multiple(() =>
        {
            Assert.That(TrashRules.RestoredLabel("Nuit bleue", ["Autre"], 64), Is.EqualTo("Nuit bleue"));
            Assert.That(TrashRules.RestoredLabel("Nuit bleue", ["nuit BLEUE"], 64), Is.EqualTo("Nuit bleue (restauré)"));
            Assert.That(TrashRules.RestoredLabel("Nuit bleue", ["Nuit bleue", "Nuit bleue (restauré)"], 64), Is.EqualTo("Nuit bleue (restauré 2)"));
            Assert.That(TrashRules.RestoredLabel(new string('b', 64), [new string('b', 64)], 64), Has.Length.LessThanOrEqualTo(64));
        });

    [Test]
    public void CanHandle_WhenRoleCanDeleteTheKind_ShouldAllowOnlyThatKind() =>
        Assert.Multiple(() =>
        {
            Assert.That(TrashKinds.All.All(k => TrashRules.CanHandle(k, [UserRoles.DevOps])), Is.True, "DevOps : tout");
            Assert.That(TrashRules.CanHandle(TrashKinds.FirewallProfile, [UserRoles.Proxmox]), Is.True);
            Assert.That(TrashRules.CanHandle(TrashKinds.Wall, [UserRoles.Proxmox]), Is.False, "« Gérer les tableaux de bord » manque");
            Assert.That(TrashRules.CanHandle(TrashKinds.Theme, [UserRoles.Support]), Is.False);
            Assert.That(TrashRules.CanHandle("inconnu", [UserRoles.DevOps]), Is.False, "type inconnu : personne");
            Assert.That(TrashKinds.All.All(k => TrashRules.RolesOf(k)!.Split(',').All(r => UserRoles.OpenTrash.Split(',').Contains(r))), Is.True,
                "l'entrée de la page admet chaque rôle qui peut supprimer un objet de la corbeille");
        });
}
