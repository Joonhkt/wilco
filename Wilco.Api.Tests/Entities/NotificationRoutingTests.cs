using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Every notification through every channel: who receives it (their rights) and how (their choice, their profiles, wilco).</summary>
[TestFixture]
public sealed class NotificationRoutingTests
{
    private static EffectiveAccessDto Access(params AccessGrant[] grants) => new() { PrincipalId = "user:1", Grants = grants };

    [Test]
    public void Chosen_WhenScopeIsUser_ShouldSendMail() =>
        Assert.Multiple(() =>
        {
            Assert.That(NotificationRouting.ChosenMail(BellPostScope.User, mailedDirectly: false), Is.True, "demande de droits expirée à l'admin demandeur : le mail choisi part");
            Assert.That(NotificationRouting.ChosenMail(BellPostScope.Capability, false), Is.True);
            Assert.That(NotificationRouting.ChosenMail(BellPostScope.Person, false), Is.False, "écrit à une personne par mail : pas remailé");
            Assert.That(NotificationRouting.ChosenMail(BellPostScope.User, mailedDirectly: true), Is.False, "mail direct à la personne ou à l'environnement du labo : déjà reçu");
        });

    [Test]
    public void FamilyOfEvent_WhenTheEventIsInTheCatalogue_ShouldHaveAFamily() =>
        // Without a family, an event never goes out through the channels chosen by a person (mail, their Teams, their webhook).
        Assert.That(NotificationCatalog.Events.Select(e => e.Id).Where(id => NotificationRouting.FamilyOfEvent(id) is null), Is.Empty);

    [Test]
    public void Covers_WhenTheNotificationTargetsAnObject_ShouldFollowTheRightsOnThatObject()
    {
        var dc1 = Access(new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc1", null));
        var vmOnly = Access(new AccessGrant(Capabilities.Infrastructure, ScopeType.Vm, AccessRules.VmScopeId("dc1", 101), null));
        var admin = Access(new AccessGrant(Capabilities.RightsManage, ScopeType.All, null, null));
        var acme = Access(new AccessGrant(Capabilities.ClientsView, ScopeType.Client, "acme", null));
        Scenarios.Run(
            ("datacenter vu", () => Assert.That(NotificationRouting.Covers(BellPostScope.Datacenter, "dc1", dc1, null), Is.True)),
            ("autre datacenter", () => Assert.That(NotificationRouting.Covers(BellPostScope.Datacenter, "dc2", dc1, null), Is.False)),
            ("une VM seulement : pas tout le datacenter", () => Assert.That(NotificationRouting.Covers(BellPostScope.Datacenter, "dc1", vmOnly, null), Is.False)),
            ("client vu", () => Assert.That(NotificationRouting.Covers(BellPostScope.Client, "acme", acme, null), Is.True)),
            ("autre client", () => Assert.That(NotificationRouting.Covers(BellPostScope.Client, "globex", acme, null), Is.False)),
            ("capacité sur tout", () => Assert.That(NotificationRouting.Covers(BellPostScope.Capability, Capabilities.RightsManage, admin, null), Is.True)),
            ("sans la capacité", () => Assert.That(NotificationRouting.Covers(BellPostScope.Capability, Capabilities.RightsManage, dc1, null), Is.False)),
            ("compte désactivé", () => Assert.That(NotificationRouting.Covers(BellPostScope.Datacenter, "dc1", dc1 with { Active = false }, null), Is.False)),
            ("sans droits calculés", () => Assert.That(NotificationRouting.Covers(BellPostScope.Datacenter, "dc1", null, null), Is.False)),
            ("à moi, quelle que soit la casse", () => Assert.That(NotificationRouting.Covers(BellPostScope.Person, "ana@example.org", null, "Ana@Example.org"), Is.True)),
            ("à une autre personne", () => Assert.That(NotificationRouting.Covers(BellPostScope.Person, "bob@example.org", admin, "ana@example.org"), Is.False)),
            ("par identifiant, sans adresse vérifiée", () => Assert.That(NotificationRouting.Covers(BellPostScope.User, "user:1", dc1, null), Is.True)),
            ("par identifiant, une autre personne", () => Assert.That(NotificationRouting.Covers(BellPostScope.User, "user:2", dc1, null), Is.False)));
    }

    [Test]
    public void Enabled_WhenChoicesComeFromThePersonHerProfilesOrWilco_ShouldTakeThePersonThenTheMostOpenProfileThenWilco()
    {
        var none = new Dictionary<(BellFamily, NotificationRoute), bool>();
        var mailOff = new Dictionary<(BellFamily, NotificationRoute), bool> { [(BellFamily.Backups, NotificationRoute.Mail)] = false };
        var defaults = new Dictionary<string, IReadOnlyDictionary<(BellFamily, NotificationRoute), bool>>
        {
            ["AdminInfra"] = new Dictionary<(BellFamily, NotificationRoute), bool> { [(BellFamily.Backups, NotificationRoute.Mail)] = true },
            ["LectureInfra"] = new Dictionary<(BellFamily, NotificationRoute), bool>
            {
                [(BellFamily.Backups, NotificationRoute.Mail)] = false, [(BellFamily.Backups, NotificationRoute.Bell)] = false
            }
        };
        Scenarios.Run(
            ("wilco : cloche oui", () => Assert.That(NotificationRouting.Enabled(BellFamily.Backups, NotificationRoute.Bell, none, defaults, []), Is.True)),
            ("wilco : mail non", () => Assert.That(NotificationRouting.Enabled(BellFamily.Backups, NotificationRoute.Mail, none, defaults, []), Is.False)),
            ("profil : mail oui", () => Assert.That(NotificationRouting.Enabled(BellFamily.Backups, NotificationRoute.Mail, none, defaults, ["AdminInfra"]), Is.True)),
            ("profil : cloche non", () => Assert.That(NotificationRouting.Enabled(BellFamily.Backups, NotificationRoute.Bell, none, defaults, ["LectureInfra"]), Is.False)),
            ("deux profils : le plus ouvert", () =>
                Assert.That(NotificationRouting.Enabled(BellFamily.Backups, NotificationRoute.Mail, none, defaults, ["LectureInfra", "AdminInfra"]), Is.True)),
            ("la personne gagne", () => Assert.That(NotificationRouting.Enabled(BellFamily.Backups, NotificationRoute.Mail, mailOff, defaults, ["AdminInfra"]), Is.False)));
    }
}
