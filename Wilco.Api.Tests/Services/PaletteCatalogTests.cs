using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class PaletteCatalogTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Matches_WhenNaturalWordOfAnAdministrationEntry_ShouldFindIt", Matches_WhenNaturalWordOfAnAdministrationEntry_ShouldFindIt),
            ("For_WhenAdmin_ShouldOfferEveryPageThenAdministrationThenWebLinksAndTheThreeHelps", For_WhenAdmin_ShouldOfferEveryPageThenAdministrationThenWebLinksAndTheThreeHelps),
            ("Of_WhenSupportRoleAndLectureInfraLostPbs_ShouldNoLongerOfferPbs", Of_WhenSupportRoleAndLectureInfraLostPbs_ShouldNoLongerOfferPbs),
            ("Ceph_ShouldOfferTheCephPageOfEachDatacenterThatHasCeph", Ceph_ShouldOfferTheCephPageOfEachDatacenterThatHasCeph),
            ("Clients_WhenSomeAreInactive_ShouldListActiveOnesByName", Clients_WhenSomeAreInactive_ShouldListActiveOnesByName),
            ("Clients_WhenTheClientHasAWebAddressAndPublicIps_ShouldFindItByThemWithoutShowingThem", Clients_WhenTheClientHasAWebAddressAndPublicIps_ShouldFindItByThemWithoutShowingThem),
            ("Administration_WhenAdmin_ShouldOfferOverviewEveryMenuPageAndEverySettingsGroup", Administration_WhenAdmin_ShouldOfferOverviewEveryMenuPageAndEverySettingsGroup),
            ("Of_WhenProxmoxRole_ShouldKeepItsPagesThroughTheDerivedRoles", Of_WhenProxmoxRole_ShouldKeepItsPagesThroughTheDerivedRoles),
            ("GoTarget_WhenPageIsAllowed_ShouldOpenItAndNeverAPageNotSeen", GoTarget_WhenPageIsAllowed_ShouldOpenItAndNeverAPageNotSeen),
            ("Contacts_WhenSearched_ShouldLeadFromTheContactToTheClient", Contacts_WhenSearched_ShouldLeadFromTheContactToTheClient),
            ("HelpTitle_WhenInterfaceIsEnglish_ShouldTranslateTheSpace", HelpTitle_WhenInterfaceIsEnglish_ShouldTranslateTheSpace),
            ("Of_WhenSession_ShouldTakeSessionRolesAndSpacesOfRights", Of_WhenSession_ShouldTakeSessionRolesAndSpacesOfRights),
            ("Administration_WhenReadOnlyInfrastructureRole_ShouldOfferNothing", Administration_WhenReadOnlyInfrastructureRole_ShouldOfferNothing),
            ("For_WhenReadingInfrastructureOnADatacenterOnly_ShouldOfferItsPagesButNeitherPbsNorAdministration", For_WhenReadingInfrastructureOnADatacenterOnly_ShouldOfferItsPagesButNeitherPbsNorAdministration),
            ("Of_WhenViewingAs_ShouldIgnoreAdminSessionAndUseRolesOfViewedPerson", Of_WhenViewingAs_ShouldIgnoreAdminSessionAndUseRolesOfViewedPerson),
            ("Of_WhenRightsNotLoaded_ShouldKeepSessionRolesWithoutSpaces", Of_WhenRightsNotLoaded_ShouldKeepSessionRolesWithoutSpaces),
            ("Rank_WhenWordOnlyInKind_ShouldComeAfterLabelsThatContainIt", Rank_WhenWordOnlyInKind_ShouldComeAfterLabelsThatContainIt),
            ("ClientOf_WhenTheVmIsInAPool_ShouldFindItsClient", ClientOf_WhenTheVmIsInAPool_ShouldFindItsClient),
            ("Of_WhenReadRoleOfFirstVersion_ShouldAddInfrastructureSpace", Of_WhenReadRoleOfFirstVersion_ShouldAddInfrastructureSpace),
            ("Of_WhenSupportRoleAndRightsUnreadable_ShouldKeepTheEntraRole", Of_WhenSupportRoleAndRightsUnreadable_ShouldKeepTheEntraRole),
            ("Contacts_WhenTheContactIsLong_ShouldKeepTheNameInTheLabelAndTheRestWholeInTheHint", Contacts_WhenTheContactIsLong_ShouldKeepTheNameInTheLabelAndTheRestWholeInTheHint),
            ("For_ShouldOfferTheTasksPageOnceWithJobsInsideIt", For_ShouldOfferTheTasksPageOnceWithJobsInsideIt),
            ("For_WhenDeveloper_ShouldOnlyOfferLaboPagesAndLaboHelp", For_WhenDeveloper_ShouldOnlyOfferLaboPagesAndLaboHelp),
            ("For_WhenViewingAsAdmin_ShouldHideAdministrationPages", For_WhenViewingAsAdmin_ShouldHideAdministrationPages),
            ("For_WhenReadRoleOfFirstVersion_ShouldOfferInfrastructureWithoutAdministrationNorLabo", For_WhenReadRoleOfFirstVersion_ShouldOfferInfrastructureWithoutAdministrationNorLabo),
            ("""PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords ("redémarrer compta", PowerAction.Reboot, "compta")""", () => PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords("redémarrer compta", PowerAction.Reboot, "compta")),
            ("""PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords ("Redemarrer compta 2", PowerAction.Reboot, "compta 2")""", () => PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords("Redemarrer compta 2", PowerAction.Reboot, "compta 2")),
            ("""PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords ("eteindre web", PowerAction.Shutdown, "web")""", () => PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords("eteindre web", PowerAction.Shutdown, "web")),
            ("""PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords ("arrêter web", PowerAction.Shutdown, "web")""", () => PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords("arrêter web", PowerAction.Shutdown, "web")),
            ("""PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords ("démarrer 104", PowerAction.Start, "104")""", () => PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords("démarrer 104", PowerAction.Start, "104")),
            ("For_WhenTokenIsSearched_ShouldLeadToMyAccount", For_WhenTokenIsSearched_ShouldLeadToMyAccount),
            ("Administration_WhenOnlyPilotageCosts_ShouldOfferTheSettingsPageAndItsPilotageGroupOnly", Administration_WhenOnlyPilotageCosts_ShouldOfferTheSettingsPageAndItsPilotageGroupOnly),
            ("Visible_WhenEntryHasNoRoleSet_ShouldShowItToEveryone", Visible_WhenEntryHasNoRoleSet_ShouldShowItToEveryone),
            ("For_WhenOperatorMetz_ShouldOnlyOfferClientsAndItsHelp", For_WhenOperatorMetz_ShouldOnlyOfferClientsAndItsHelp),
            ("Administration_WhenRightsOnlyOnAccounts_ShouldOfferTheRightsPageWithoutSettingsGroups", Administration_WhenRightsOnlyOnAccounts_ShouldOfferTheRightsPageWithoutSettingsGroups),
            ("For_WhenAdmin_ShouldNoLongerOfferCephAsATopLevelPage", For_WhenAdmin_ShouldNoLongerOfferCephAsATopLevelPage),
            ("For_WhenSupport_ShouldOfferLaboAndClientsWithTheirHelps", For_WhenSupport_ShouldOfferLaboAndClientsWithTheirHelps),
            ("""Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind ("Paramètres Page Réglages", "parametres", true)""", () => Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind("Paramètres Page Réglages", "parametres", true)),
            ("""Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind ("Éole Énergie Client eole", "énergie eole", true)""", () => Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind("Éole Énergie Client eole", "énergie eole", true)),
            ("""Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind ("Santé Page", "SANTE", true)""", () => Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind("Santé Page", "SANTE", true)),
            ("""Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind ("Santé Page", "sante zzz", false)""", () => Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind("Santé Page", "sante zzz", false)),
            ("StartsWith_WhenAccentsDiffer_ShouldMatch", StartsWith_WhenAccentsDiffer_ShouldMatch),
            ("Ceph_WhenNoDatacenterHasCeph_ShouldOfferNothing", Ceph_WhenNoDatacenterHasCeph_ShouldOfferNothing),
            ("""PowerIntent_WhenNoVerbFirstOrNothingAfter_ShouldBeNull ("redémarrer")""", () => PowerIntent_WhenNoVerbFirstOrNothingAfter_ShouldBeNull("redémarrer")),
            ("""PowerIntent_WhenNoVerbFirstOrNothingAfter_ShouldBeNull ("compta redémarrer")""", () => PowerIntent_WhenNoVerbFirstOrNothingAfter_ShouldBeNull("compta redémarrer")),
            ("""PowerIntent_WhenNoVerbFirstOrNothingAfter_ShouldBeNull ("migrer compta")""", () => PowerIntent_WhenNoVerbFirstOrNothingAfter_ShouldBeNull("migrer compta")),
            ("""Matches_WhenAPhoneIsTypedWithoutSpaces_ShouldFindTheSpacedOne ("0199004100")""", () => Assert.That(Matches_WhenAPhoneIsTypedWithoutSpaces_ShouldFindTheSpacedOne("0199004100"), Is.EqualTo(true))),
            ("""Matches_WhenAPhoneIsTypedWithoutSpaces_ShouldFindTheSpacedOne ("01 99")""", () => Assert.That(Matches_WhenAPhoneIsTypedWithoutSpaces_ShouldFindTheSpacedOne("01 99"), Is.EqualTo(true))),
            ("""Matches_WhenAPhoneIsTypedWithoutSpaces_ShouldFindTheSpacedOne ("0199004199")""", () => Assert.That(Matches_WhenAPhoneIsTypedWithoutSpaces_ShouldFindTheSpacedOne("0199004199"), Is.EqualTo(false))));

        void Matches_WhenNaturalWordOfAnAdministrationEntry_ShouldFindIt()
        {
            (string typed, string href)[] cases =
            [
                ("token", "/infrastructure?tab=token"),
                ("clé api", "/infrastructure?tab=token"),
                ("utilisateurs", "/rights"),
                ("historique", "/audit"),
                ("marque", "/settings?g=marque"),
                ("smtp", "/integrations"),
            ];
            var entries = PaletteCatalog.Administration(Session(_AdminRights, UserRoles.DevOps));
            var fautes = new List<string>();
            foreach (var (typed, href) in cases)
            {
                var entry = entries.Single(e => e.Href == href);
                if (!PaletteCatalog.Matches($"{entry.Label} {entry.Kind} {entry.Hint} {entry.Keywords}", typed.Split(' ')))
                    fautes.Add($"({typed}) : n'ouvre pas {href}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void For_WhenAdmin_ShouldOfferEveryPageThenAdministrationThenWebLinksAndTheThreeHelps()
        {
            var access = Session(_AdminRights, UserRoles.DevOps);
            var entries = PaletteCatalog.For(access);
            var administration = PaletteCatalog.Administration(access);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Take(PaletteCatalog.Pages.Count), Is.EqualTo(PaletteCatalog.Pages));
                // Administration pages grouped, in the order of the Administration menu, just before the web links and the helps.
                Assert.That(administration, Is.Not.Empty);
                Assert.That(entries.Skip(PaletteCatalog.Pages.Count).Take(administration.Count), Is.EqualTo(administration));
                // Reverse proxy and web links: filed with the help, as in the sidebar.
                Assert.That(entries.Skip(PaletteCatalog.Pages.Count + administration.Count).Select(e => e.Label),
                    Is.EqualTo(new[] { "Reverse proxy", "Liens web", "Aide — Infrastructure", "Aide — Labo", "Aide — Clients" }));
                Assert.That(entries.Select(e => e.Href), Is.Unique);
                Assert.That(PaletteCatalog.Pages.Select(e => e.Href).Where(h => AdministrationMenu.Find(h) is not null), Is.Empty,
                    "une page d'administration vient du menu Administration, pas de PaletteCatalog.Pages");
            });
        }

        void Of_WhenSupportRoleAndLectureInfraLostPbs_ShouldNoLongerOfferPbs()
        {
            // Entra role "Support": it is worth "Infra read-only", modified here without the PBS; the API refuses the PBS, the menu no longer offers them.
            var rights = new EffectiveAccessDto
            {
                PrincipalId = "entra-id", Spaces = [Spaces.Infrastructure],
                Roles = [.. FunctionCatalog.DefaultFunctions(Profiles.LectureInfra).Where(f => f != Capabilities.Pbs).Select(UserRoles.Of)]
            };

            var access = Session(rights, UserRoles.Support);

            Assert.Multiple(() =>
            {
                Assert.That(access.Roles, Does.Not.Contain(UserRoles.Support), "rôle Entra remplacé par les rôles dérivés de ses fonctions");
                Assert.That(access.InAny(UserRoles.ReadInventory), Is.True);
                Assert.That(access.InAny(UserRoles.ReadPbs), Is.False);
                Assert.That(Hrefs(access), Does.Not.Contain("/pbs"));
            });
        }

        void Ceph_ShouldOfferTheCephPageOfEachDatacenterThatHasCeph()
        {
            CephDatacenterDto[] presence =
            [
                new() { Datacenter = new DatacenterRef("dc-b", "Paris", DatacenterProtection.Production), Installed = true, Health = "HEALTH_OK" },
                new() { Datacenter = new DatacenterRef("dc-a", "Lille", DatacenterProtection.Test), Installed = false },
                new() { Datacenter = new DatacenterRef("dc c", "Annecy", DatacenterProtection.Test), Installed = true, Health = "HEALTH_WARN" },
                new() { Datacenter = new DatacenterRef("dc-d", "Brest", DatacenterProtection.Test), Error = "injoignable" }
            ];

            var entries = PaletteCatalog.Ceph(presence);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.Label), Is.EqualTo(new[] { "Annecy : Ceph", "Paris : Ceph" }), "ceux qui ont Ceph, par nom");
                Assert.That(entries.Select(e => e.Href), Is.EqualTo(new[] { "/datacenters/dc%20c?tab=ceph", "/datacenters/dc-b?tab=ceph" }));
                Assert.That(entries.All(e => e.Roles == UserRoles.ReadInventory && e.Icon == "bi-diagram-3"), Is.True);
            });
        }

        void Clients_WhenSomeAreInactive_ShouldListActiveOnesByName()
        {
            ClientChoiceDto[] clients =
            [
                new("delta", "Delta Santé", "Metz", true), new("acme", "ACME Industrie", null, true), new("eole", "Éole Énergie", "Metz", false)
            ];

            var entries = PaletteCatalog.Clients(clients);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.Label), Is.EqualTo(new[] { "ACME Industrie : fiche client", "Delta Santé : fiche client" }),
                    "clients actifs, par raison sociale");
                Assert.That(entries.Select(e => e.Href), Is.EqualTo(new[] { "/clients/acme", "/clients/delta" }));
                Assert.That(entries.Select(e => e.Hint), Is.EqualTo(new[] { "acme", "delta · Metz" }), "code, et datacenter s'il est connu");
                Assert.That(entries.All(e => e.Roles == UserRoles.UseClients && e.Kind == "Client"), Is.True);
            });
        }

        void Clients_WhenTheClientHasAWebAddressAndPublicIps_ShouldFindItByThemWithoutShowingThem()
        {
            var checks = new ClientChecksDto
            {
                Code = "citadel", AppUrl = "https://app.citadel.example/",
                Network = new ClientNetworkDto { PublicIps = [new ClientNetworkEntryDto("203.0.113.13")] }
            };
            var entry = PaletteCatalog.Clients([new ClientChoiceDto("citadel", "Citadelle Assurances", "Metz", true, Keywords: ClientRules.SearchKeywords(checks))]).Single();

            Assert.Multiple(() =>
            {
                foreach (var typed in new[] { "app.citadel.example", "citadel.example", "203.0.113.13" })
                    Assert.That(PaletteCatalog.Matches($"{entry.Label} {entry.Kind} {entry.Hint} {entry.Keywords}", [typed]), Is.True, typed);
                Assert.That(entry.Hint, Does.Not.Contain("203.0.113.13"), "cherché, pas affiché");
            });
        }

        void Administration_WhenAdmin_ShouldOfferOverviewEveryMenuPageAndEverySettingsGroup()
        {
            var access = Session(_AdminRights, UserRoles.DevOps);
            var hrefs = PaletteCatalog.Administration(access).Select(e => e.Href).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(hrefs, Is.Unique);
                Assert.That(hrefs[0], Is.EqualTo(AdministrationMenu.BasePath));
                Assert.That(hrefs, Is.SupersetOf(AdministrationMenu.Groups.SelectMany(g => g.Entries).Select(e => e.Href)), "toutes les pages de la barre latérale");
                Assert.That(hrefs, Is.SupersetOf(AdministrationMenu.Groups.SelectMany(g => g.Entries).SelectMany(e => e.Shortcuts ?? []).Select(s => s.Href)));
                Assert.That(hrefs, Is.SupersetOf(SettingGroups.All.Select(PaletteCatalog.SettingsGroupHref)), "une entrée par tuile de la page Paramètres");
                Assert.That(PaletteCatalog.Administration(access).All(e => e.Kind == "Administration" && e.Manage), Is.True);
            });
        }

        void Of_WhenProxmoxRole_ShouldKeepItsPagesThroughTheDerivedRoles()
        {
            var rights = new EffectiveAccessDto
            {
                PrincipalId = "entra-id", Spaces = [Spaces.Infrastructure], Roles = [.. FunctionCatalog.LegacyProxmoxFunctions.Select(UserRoles.Of)]
            };

            var access = Session(rights, UserRoles.Proxmox);

            Assert.Multiple(() =>
            {
                Assert.That(access.InAny(UserRoles.ReadInventory), Is.True);
                Assert.That(access.InAny(UserRoles.ReadPbs), Is.True);
                Assert.That(access.InAny(UserRoles.ManageDatacenters), Is.False);
            });
        }

        void GoTarget_WhenPageIsAllowed_ShouldOpenItAndNeverAPageNotSeen()
        {
            string[] allowed = ["/", "/inventory", "/lab"];
            Assert.Multiple(() =>
            {
                Assert.That(PaletteCatalog.GoTarget('v', allowed), Is.EqualTo("/inventory"));
                Assert.That(PaletteCatalog.GoTarget('L', allowed), Is.EqualTo("/lab"), "majuscule acceptée");
                Assert.That(PaletteCatalog.GoTarget('c', allowed), Is.Null, "Clients non permis");
                Assert.That(PaletteCatalog.GoTarget('h', []), Is.EqualTo("/help"), "l'aide est toujours permise");
                Assert.That(PaletteCatalog.GoTarget('z', allowed), Is.Null);
                Assert.That(PaletteCatalog.GoShortcuts.Select(s => s.Key).Distinct().Count(), Is.EqualTo(PaletteCatalog.GoShortcuts.Count), "une lettre par page");
            });
        }

        void Contacts_WhenSearched_ShouldLeadFromTheContactToTheClient()
        {
            ClientChoiceDto[] clients =
            [
                new("DELTA", "Delta Santé", "Paris", true, "Céline Martin"), new("ACME", "ACME", "Paris", true), new("OLD", "Ancien", null, false, "Paul")
            ];

            var entries = PaletteCatalog.Contacts(clients);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.Label), Is.EqualTo(new[] { "Céline Martin → Delta Santé" }), "sans contact ou inactif : rien");
                Assert.That(entries[0].Href, Is.EqualTo(AppLinks.Client("DELTA")));
            });
        }

        // <summary>In English, "Help — Labo" was shown in the palette.</summary>
        void HelpTitle_WhenInterfaceIsEnglish_ShouldTranslateTheSpace()
        {
            var (culture, uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Languages.EnglishCulture;
                Assert.That(PaletteCatalog.HelpTitle(Spaces.Labo), Does.EndWith("Lab"));
            }
            finally
            {
                (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, uiCulture);
            }
        }

        void Of_WhenSession_ShouldTakeSessionRolesAndSpacesOfRights()
        {
            var access = Session(_SupportRights, UserRoles.WilcoLabo, UserRoles.WilcoClients);

            Assert.Multiple(() =>
            {
                Assert.That(access.Roles, Is.EquivalentTo(new[] { UserRoles.WilcoLabo, UserRoles.WilcoClients }));
                Assert.That(access.Spaces, Is.EqualTo(new[] { Spaces.Labo, Spaces.Clients }));
                Assert.That(access.Home, Is.EqualTo(Spaces.Clients), "Support client : les clients d'abord, pas le Labo");
                Assert.That(access.InAny(UserRoles.UseClients), Is.True);
                Assert.That(access.InAny(UserRoles.ReadInventory), Is.False);
            });
        }

        void Administration_WhenReadOnlyInfrastructureRole_ShouldOfferNothing()
        {
            var access = Session(new EffectiveAccessDto { PrincipalId = "entra-id", Roles = [.. FunctionCatalog.DefaultFunctions(Profiles.LectureInfra).Select(UserRoles.Of)] }, UserRoles.Support);
            var hrefs = PaletteCatalog.For(access).Select(e => e.Href).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(PaletteCatalog.Administration(access), Is.Empty);
                Assert.That(hrefs, Has.None.EqualTo("/rights"));
                Assert.That(hrefs, Has.None.EqualTo("/infrastructure?tab=token"), "pas de « Jetons d'API »");
            });
        }

        void For_WhenReadingInfrastructureOnADatacenterOnly_ShouldOfferItsPagesButNeitherPbsNorAdministration()
        {
            // "Infra read-only" on a datacenter: role derived from "See the infrastructure" only (PBS are read on all).
            var reader = new EffectiveAccessDto { PrincipalId = "user:astreinte", Spaces = [Spaces.Infrastructure], Roles = [UserRoles.Of(Capabilities.Infrastructure)] };
            var hrefs = Hrefs(Session(reader, UserRoles.Of(Capabilities.Infrastructure))).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(hrefs, Is.SupersetOf(new[] { "/", "/inventory", "/health", "/tasks", "/datacenters" }));
                Assert.That(hrefs.Intersect(new[] { "/pbs", "/rights", "/audit", "/infrastructure", "/lab" }), Is.Empty);
                Assert.That(hrefs, Has.None.EqualTo("/tools?tool=maintenance"), "pas de « Maintenance d'un nœud » sans la fonction");
            });
        }

        void Of_WhenViewingAs_ShouldIgnoreAdminSessionAndUseRolesOfViewedPerson()
        {
            var access = UiAccess.Of(role => role == UserRoles.DevOps, _DeveloperRights with { ViewAs = true }, viewingAs: true);

            Assert.Multiple(() =>
            {
                Assert.That(access.Roles, Is.EquivalentTo(new[] { UserRoles.WilcoLabo }));
                Assert.That(access.Spaces, Is.EqualTo(new[] { Spaces.Labo }));
                Assert.That(access.ViewingAs, Is.True);
            });
        }

        void Of_WhenRightsNotLoaded_ShouldKeepSessionRolesWithoutSpaces()
        {
            var access = Session(null, UserRoles.WilcoLabo);

            Assert.Multiple(() =>
            {
                Assert.That(access.Spaces, Is.Empty);
                Assert.That(access.Home, Is.Null);
                Assert.That(access.InAny(UserRoles.UseLabo), Is.True);
            });
        }

        void Rank_WhenWordOnlyInKind_ShouldComeAfterLabelsThatContainIt()
        {
            string[] words = ["web"];
            Assert.Multiple(() =>
            {
                Assert.That(PaletteCatalog.Rank("Web : liens", words), Is.EqualTo(0));
                Assert.That(PaletteCatalog.Rank("214 web-demo1", words), Is.EqualTo(1), "une VM « …-web… » passe avant les liens web");
                Assert.That(PaletteCatalog.Rank("pve-node-01 : interface Proxmox", words), Is.EqualTo(2));
            });
        }

        void ClientOf_WhenTheVmIsInAPool_ShouldFindItsClient()
        {
            ClientChoiceDto[] clients = [new("DELTA", "Delta Santé", "Paris", true, null, "paris", "delta"), new("ACME", "ACME", "Lyon", true, null, "lyon", "delta")];

            Assert.Multiple(() =>
            {
                Assert.That(PaletteCatalog.ClientOf(clients, "paris", "delta")?.Code, Is.EqualTo("DELTA"));
                Assert.That(PaletteCatalog.ClientOf(clients, "paris", null), Is.Null);
                Assert.That(PaletteCatalog.ClientOf(clients, "paris", "autre"), Is.Null);
            });
        }

        void Of_WhenReadRoleOfFirstVersion_ShouldAddInfrastructureSpace()
        {
            // Entra role "Support" (inventory read) without a profile: the infrastructure remains its area.
            var access = Session(new EffectiveAccessDto { PrincipalId = "entra-id", Roles = [.. FunctionCatalog.DefaultFunctions(Profiles.LectureInfra).Select(UserRoles.Of)] }, UserRoles.Support);

            Assert.Multiple(() =>
            {
                Assert.That(access.Spaces, Is.EqualTo(new[] { Spaces.Infrastructure }));
                Assert.That(access.Home, Is.EqualTo(Spaces.Infrastructure));
            });
        }

        void Of_WhenSupportRoleAndRightsUnreadable_ShouldKeepTheEntraRole()
        {
            // Unreadable rights (API unreachable): the Entra role applies, the API decides at each call.
            var access = Session(null, UserRoles.Support);

            Assert.Multiple(() =>
            {
                Assert.That(access.InAny(UserRoles.ReadInventory), Is.True);
                Assert.That(access.InAny(UserRoles.ReadPbs), Is.True);
            });
        }

        void Contacts_WhenTheContactIsLong_ShouldKeepTheNameInTheLabelAndTheRestWholeInTheHint()
        {
            var entry = PaletteCatalog.Contacts([new ClientChoiceDto("citadel", "Citadelle Assurances", "Metz", true,
                "Isabelle Moreau · DSI · 01 99 00 41 00 · i.moreau@citadel.example")]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(entry.Label, Is.EqualTo("Isabelle Moreau → Citadelle Assurances"));
                Assert.That(entry.Hint, Is.EqualTo("DSI · 01 99 00 41 00 · i.moreau@citadel.example"), "adresse entière, cherchée et lue");
            });
        }

        void For_ShouldOfferTheTasksPageOnceWithJobsInsideIt()
        {
            var entries = PaletteCatalog.For(Session(_AdminRights, UserRoles.DevOps));

            Assert.Multiple(() =>
            {
                Assert.That(entries.Count(e => e.Href.StartsWith("/tasks", StringComparison.Ordinal)), Is.EqualTo(1), "Tâches seule, jobs wilco compris");
                Assert.That(entries.Single(e => e.Href == "/tasks").Hint, Does.Contain("opérations " + global::Entities.Localization.AppIdentity.Name));
            });
        }

        void For_WhenDeveloper_ShouldOnlyOfferLaboPagesAndLaboHelp()
        {
            var entries = PaletteCatalog.For(Session(_DeveloperRights, UserRoles.WilcoLabo));

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.Href), Is.EqualTo(new[] { "/lab", "/lab/new", "/account", "/help?espace=labo" }));
                Assert.That(entries[^1].Label, Is.EqualTo("Aide — Labo"));
            });
        }

        void For_WhenViewingAsAdmin_ShouldHideAdministrationPages()
        {
            var hrefs = Hrefs(UiAccess.Of(role => role == UserRoles.DevOps, _AdminRights with { ViewAs = true }, viewingAs: true)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(hrefs, Is.SupersetOf(new[] { "/inventory", "/lab" }));
                Assert.That(hrefs.Intersect(new[] { "/rights", "/audit", "/lab/settings", "/lab/all", "/infrastructure" }), Is.Empty);
            });
        }

        void For_WhenReadRoleOfFirstVersion_ShouldOfferInfrastructureWithoutAdministrationNorLabo()
        {
            var hrefs = Hrefs(Session(new EffectiveAccessDto { PrincipalId = "entra-id", Roles = [.. FunctionCatalog.DefaultFunctions(Profiles.LectureInfra).Select(UserRoles.Of)] }, UserRoles.Support)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(hrefs, Is.SupersetOf(new[] { "/", "/inventory", "/links", "/help?espace=infrastructure" }));
                Assert.That(hrefs.Intersect(new[] { "/rights", "/lab", "/clients", "/help?espace=labo" }), Is.Empty);
            });
        }

        void PowerIntent_WhenAVerbLeadsTheSearch_ShouldGiveTheGestureAndTheVmWords(string query, PowerAction action, string rest)
        {
            var intent = PaletteCatalog.PowerIntent(query.Split(' '));

            Assert.That(intent, Is.Not.Null);
            Assert.That(intent!.Value.Action, Is.EqualTo(action));
            Assert.That(string.Join(' ', intent.Value.Words), Is.EqualTo(rest));
        }

        void For_WhenTokenIsSearched_ShouldLeadToMyAccount()
        {
            var found = PaletteCatalog.For(Session(_DeveloperRights, UserRoles.WilcoLabo))
                .Where(e => PaletteCatalog.Matches($"{e.Label} {e.Kind} {e.Hint} {e.Keywords}", ["jeton"])).Select(e => e.Href);

            Assert.That(found, Does.Contain("/account"));
        }

        void Administration_WhenOnlyPilotageCosts_ShouldOfferTheSettingsPageAndItsPilotageGroupOnly()
        {
            var rights = new EffectiveAccessDto { PrincipalId = "user:dg", Roles = [UserRoles.WilcoPilotage, UserRoles.Of(Capabilities.PilotageCosts)] };

            Assert.That(PaletteCatalog.Administration(Session(rights, [.. rights.Roles])).Select(e => e.Href),
                Is.EqualTo(new[] { "/settings", "/settings?g=pilotage" }));
        }

        void Visible_WhenEntryHasNoRoleSet_ShouldShowItToEveryone()
        {
            var everyone = new PaletteEntry("Navigation", "/help/navigation", "bi-file-text", "Aide", null, null);
            var operators = new PaletteEntry("Outil", "/tools?tool=ha", "bi-tools", "Outil", null, UserRoles.PowerVm);

            Assert.That(PaletteCatalog.Visible(Session(_DeveloperRights, UserRoles.WilcoLabo), [everyone, operators]), Is.EqualTo(new[] { everyone }));
        }

        void For_WhenOperatorMetz_ShouldOnlyOfferClientsAndItsHelp()
        {
            var rights = new EffectiveAccessDto { PrincipalId = "user:marc", Spaces = [Spaces.Clients], Roles = [UserRoles.WilcoClients] };

            Assert.That(Hrefs(Session(rights, UserRoles.WilcoClients)), Is.EqualTo(new[] { "/clients", "/account", "/help?espace=clients" }));
        }

        void Administration_WhenRightsOnlyOnAccounts_ShouldOfferTheRightsPageWithoutSettingsGroups()
        {
            var access = Session(new EffectiveAccessDto { PrincipalId = "user:1" }, UserRoles.Of(Capabilities.ViewAs));

            Assert.That(PaletteCatalog.Administration(access).Select(e => e.Href), Is.EqualTo(new[] { "/rights" }));
        }

        void For_WhenAdmin_ShouldNoLongerOfferCephAsATopLevelPage()
        {
            var entries = PaletteCatalog.For(Session(_AdminRights, UserRoles.DevOps, UserRoles.WilcoLabo, UserRoles.WilcoClients));

            Assert.That(entries.Select(e => e.Href), Has.None.EqualTo("/ceph").And.None.StartWith("/ceph?"), "Ceph est une partie de chaque datacenter");
        }

        void For_WhenSupport_ShouldOfferLaboAndClientsWithTheirHelps() =>
            Assert.That(Hrefs(Session(_SupportRights, UserRoles.WilcoLabo, UserRoles.WilcoClients)),
                Is.EqualTo(new[] { "/lab", "/lab/new", "/clients", "/account", "/help?espace=labo", "/help?espace=clients" }));

        void Matches_WhenWordsAreTypedWithoutAccents_ShouldStillFind(string text, string typed, bool expected) =>
            Assert.That(PaletteCatalog.Matches(text, typed.Split(' ')), Is.EqualTo(expected));

        void StartsWith_WhenAccentsDiffer_ShouldMatch() =>
            Assert.That(PaletteCatalog.StartsWith("Paramètres", "param"), Is.True);

        void Ceph_WhenNoDatacenterHasCeph_ShouldOfferNothing() =>
            Assert.That(PaletteCatalog.Ceph([new CephDatacenterDto { Datacenter = new DatacenterRef("dc", "Lille", DatacenterProtection.Test) }]), Is.Empty);

        void PowerIntent_WhenNoVerbFirstOrNothingAfter_ShouldBeNull(string query) =>
            Assert.That(PaletteCatalog.PowerIntent(query.Split(' ')), Is.Null);

        bool Matches_WhenAPhoneIsTypedWithoutSpaces_ShouldFindTheSpacedOne(string typed) =>
            PaletteCatalog.Matches("Isabelle Moreau 01 99 00 41 00 → Citadelle Assurances", typed.Split(' '));
    }

    /// <summary>
    ///     Guard: each tool page of <c>Pages/Tools</c> (<c>@page "/tools/x"</c>) is opened by global search.
    ///     The tools of <c>ToolCatalog</c> (including "ram-reclaim") and the danger zone ("remove-node") come into the palette from elsewhere.
    /// </summary>
    [Test]
    public void For_WhenAdmin_ShouldOfferEveryToolPageOfThePagesToolsFolder()
    {
        string[] offeredElsewhere = ["ram-reclaim", "remove-node"];
        var hrefs = Hrefs(Session(_AdminRights, UserRoles.DevOps, UserRoles.WilcoLabo, UserRoles.WilcoClients)).ToList();
        var slugs = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools"), "*.razor")
            .SelectMany(f => File.ReadLines(f).Take(3))
            .Select(l => System.Text.RegularExpressions.Regex.Match(l, "^@page \"/tools/([a-z-]+)\"$"))
            .Where(m => m.Success).Select(m => m.Groups[1].Value)
            .Where(slug => !offeredElsewhere.Contains(slug))
            .ToList();

        Assert.That(slugs, Is.Not.Empty);
        Assert.That(slugs.Where(slug => !hrefs.Any(h => h == $"/tools/{slug}" || h.StartsWith($"/tools/{slug}?", StringComparison.Ordinal))), Is.Empty,
            "page d'outil absente de la palette (recherche globale)");
    }

    private static readonly EffectiveAccessDto _AdminRights = new()
    {
        PrincipalId = "user:admin", Spaces = [Spaces.Infrastructure, Spaces.Labo, Spaces.Clients],
        Roles = [UserRoles.DevOps, UserRoles.WilcoLabo, UserRoles.WilcoClients]
    };

    private static readonly EffectiveAccessDto _DeveloperRights = new()
    {
        PrincipalId = "user:julie", Spaces = [Spaces.Labo], Roles = [UserRoles.WilcoLabo]
    };

    private static readonly EffectiveAccessDto _SupportRights = new()
    {
        PrincipalId = "user:sarah", Spaces = [Spaces.Labo, Spaces.Clients], Roles = [UserRoles.WilcoLabo, UserRoles.WilcoClients]
    };

    private static UiAccess Session(EffectiveAccessDto? rights, params string[] roles) => UiAccess.Of(role => roles.Contains(role), rights, viewingAs: false, modulesOpen: true);

    private static IEnumerable<string> Hrefs(UiAccess access) => PaletteCatalog.For(access).Select(e => e.Href);
}
