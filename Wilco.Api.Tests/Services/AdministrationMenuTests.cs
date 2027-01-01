using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Menu of the Administration page: order Settings → Infra → Permissions → Log, pages and groups hidden without the right, nothing
///     in "view as", page opened by the button (key figures from two pages on, otherwise the only allowed one), recognized addresses
///     (breadcrumb, sidebar button) and Ctrl+K palette.
/// </summary>
[TestFixture]
public sealed class AdministrationMenuTests
{
    private static readonly EffectiveAccessDto _AdminRights = new()
    {
        PrincipalId = "user:admin", Spaces = [Spaces.Infrastructure, Spaces.Labo, Spaces.Clients],
        Roles = [UserRoles.DevOps, UserRoles.WilcoLabo, UserRoles.WilcoClients]
    };

    private static readonly EffectiveAccessDto _DeveloperRights = new()
    {
        PrincipalId = "user:julie", Spaces = [Spaces.Labo], Roles = [UserRoles.WilcoLabo]
    };

    private static UiAccess Session(EffectiveAccessDto? rights, params string[] roles) => UiAccess.Of(role => roles.Contains(role), rights, viewingAs: false, modulesOpen: true);

    private static UiAccess Admin => Session(_AdminRights, UserRoles.DevOps);

    private static AdministrationEntry Entry(string href, string roles) => new(href.TrimStart('/'), href, "bi-gear", roles, "");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReadAudit_WhenOnlyMaintainingNodes_ShouldNotShowTheAuditLinks", ReadAudit_WhenOnlyMaintainingNodes_ShouldNotShowTheAuditLinks),
            ("IsAdministration_WhenPath_ShouldTellIfTheAdministrationButtonIsActive", IsAdministration_WhenPath_ShouldTellIfTheAdministrationButtonIsActive),
            ("For_WhenRoleOpensOnlySomePages_ShouldHideThePagesAndTheGroupsLeftEmpty", For_WhenRoleOpensOnlySomePages_ShouldHideThePagesAndTheGroupsLeftEmpty),
            ("Find_WhenPageOfTheMenuWithParametersOrSubPath_ShouldReturnItsEntry", Find_WhenPageOfTheMenuWithParametersOrSubPath_ShouldReturnItsEntry),
            ("Find_WhenPathOutsideTheMenuPages_ShouldReturnNull", Find_WhenPathOutsideTheMenuPages_ShouldReturnNull),
            ("Groups_ShouldGiveEachPageOnceWithItsLabelIconAndRoleSet", Groups_ShouldGiveEachPageOnceWithItsLabelIconAndRoleSet),
            ("Groups_ShouldBeInOrderSettingsInfraRightsLog", Groups_ShouldBeInOrderSettingsInfraRightsLog),
            ("For_WhenOnlyPilotageCosts_ShouldOpenTheSettingsPageOnly", For_WhenOnlyPilotageCosts_ShouldOpenTheSettingsPageOnly),
            ("PaletteAdministration_WhenAdmin_ShouldListPagesThenTheirTabsInMenuOrderUnderAdministration", PaletteAdministration_WhenAdmin_ShouldListPagesThenTheirTabsInMenuOrderUnderAdministration),
            ("Home_WhenOnlyOnePageOrNone_ShouldOpenThatPageOrNothing", Home_WhenOnlyOnePageOrNone_ShouldOpenThatPageOrNothing),
            ("For_WhenViewingAsAdmin_ShouldShowNothing", For_WhenViewingAsAdmin_ShouldShowNothing),
            ("For_WhenViewAsGivenAlone_ShouldOfferTheRightsPage", For_WhenViewAsGivenAlone_ShouldOfferTheRightsPage),
            ("For_WhenReadOnlyInfrastructureRole_ShouldShowNothing", For_WhenReadOnlyInfrastructureRole_ShouldShowNothing),
            ("For_WhenAdmin_ShouldShowEveryGroupAndPageInOrder", For_WhenAdmin_ShouldShowEveryGroupAndPageInOrder),
            ("For_WhenTheModulesAreClosed_ShouldLeaveOnlyTheirPageOut", For_WhenTheModulesAreClosed_ShouldLeaveOnlyTheirPageOut),
            ("For_WhenDeveloper_ShouldShowNothing", For_WhenDeveloper_ShouldShowNothing),
            ("PaletteAdministration_WhenViewingAsOrWithoutAdministration_ShouldBeEmpty", PaletteAdministration_WhenViewingAsOrWithoutAdministration_ShouldBeEmpty),
            ("Home_WhenAdmin_ShouldOpenTheAdministrationPage", Home_WhenAdmin_ShouldOpenTheAdministrationPage));

        void IsAdministration_WhenPath_ShouldTellIfTheAdministrationButtonIsActive()
        {
            (string path, bool expected)[] cases =
            [
                ("/administration", true),
                ("/Administration/", true),
                ("/administration?x=1", true),
                ("/audit", true),
                ("/infrastructure?tab=token", true),
                ("/help", false),
                ("/links", false),
                ("/datacenters/dc1", false),
                ("/", false),
            ];
            var fautes = new List<string>();
            foreach (var (path, expected) in cases)
            {
                var obtenu = AdministrationMenu.IsAdministration(path);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({path}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void For_WhenRoleOpensOnlySomePages_ShouldHideThePagesAndTheGroupsLeftEmpty()
        {
            AdministrationGroup[] groups =
            [
                new("Paramètres", [Entry("/a", UserRoles.ManageSettings)]),
                new("Infra", [Entry("/b", UserRoles.ReadInventory), Entry("/c", UserRoles.UseClients)]),
                new("Droits", [Entry("/d", UserRoles.PowerVm)]),
                new("Log", [Entry("/e", UserRoles.ReadInventory)])
            ];
            var support = Session(new EffectiveAccessDto { PrincipalId = "entra-id", Roles = [.. FunctionCatalog.DefaultFunctions(Profiles.LectureInfra).Select(UserRoles.Of)] }, UserRoles.Support);

            var menu = AdministrationMenu.For(support, groups);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Select(g => g.Label), Is.EqualTo(new[] { "Infra", "Log" }));
                Assert.That(menu.SelectMany(g => g.Entries).Select(e => e.Href), Is.EqualTo(new[] { "/b", "/e" }));
                Assert.That(AdministrationMenu.Home(menu), Is.EqualTo("/administration"), "deux pages permises : la page Administration et ses chiffres clés");
                Assert.That(AdministrationMenu.HasOverview(menu), Is.True);
                Assert.That(groups[1].Entries, Has.Count.EqualTo(2), "le menu d'origine n'est pas modifié");
            });
        }

        void Find_WhenPageOfTheMenuWithParametersOrSubPath_ShouldReturnItsEntry()
        {
            (string path, string expected)[] cases =
            [
                ("/settings", "/settings"),
                ("/SETTINGS", "/settings"),
                ("/infrastructure?tab=pbs", "/infrastructure"),
                ("/integrations?tab=journal#haut", "/integrations"),
                ("/audit/", "/audit"),
                ("/rights/groupes", "/rights"),
            ];
            var fautes = new List<string>();
            foreach (var (path, expected) in cases)
            {
                var obtenu = AdministrationMenu.Find(path)?.Href;
                if (!Equals(obtenu, expected))
                    fautes.Add($"({path}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Find_WhenPathOutsideTheMenuPages_ShouldReturnNull()
        {
            string[] cases =
            [
                "/",
                "/links",
                "/infrastructures",
                "/parametres-x",
                "/lab/settings",
                "/administration",
            ];
            var fautes = new List<string>();
            foreach (var path in cases)
            {
                var obtenu = AdministrationMenu.Find(path);
                if (obtenu is not null)
                    fautes.Add($"({path}) : attendu null, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Groups_ShouldGiveEachPageOnceWithItsLabelIconAndRoleSet()
        {
            // Pages from here (those of the modules, Entities/Modules, are guarded by ModuleCatalogTests).
            var modules = global::Entities.Modules.ModuleCatalog.AdministrationPages.Select(p => p.Page.Href).ToHashSet(StringComparer.Ordinal);
            var entries = AdministrationMenu.Groups.SelectMany(g => g.Entries).Where(e => !modules.Contains(e.Href)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationMenu.Groups.SelectMany(g => g.Entries).Select(e => e.Href), Is.Unique);
                Assert.That(entries.Select(e => e.Label), Is.EqualTo(new[] { "Paramètres", "Intégrations", "Modules", "Datacenters et PBS", "Certificats", "État de wilco", "Droits", "Exporter / Importer", "Journal d'audit", "Corbeille" }));
                Assert.That(entries.Select(e => e.Roles), Is.EqualTo(new[]
                {
                    UserRoles.OpenSettings, UserRoles.ManageIntegrations, UserRoles.ManageSettings, UserRoles.ManageDatacenters, UserRoles.ManageCertificates, UserRoles.ReadWilcoState, UserRoles.ReadAccounts, UserRoles.TransferConfiguration, UserRoles.ReadAudit, UserRoles.OpenTrash
                }));
                Assert.That(entries.All(e => e.Icon.StartsWith("bi-", StringComparison.Ordinal) && e.Hint.Length > 0), Is.True);
                // A tab address stays on its page: the breadcrumb and the menu attach it to its entry.
                var tabs = entries.SelectMany(e => (e.Shortcuts ?? []).Select(s => (Page: e.Href, Tab: s.Href))).ToList();
                Assert.That(tabs, Has.Count.EqualTo(3));
                Assert.That(tabs.All(t => AdministrationMenu.Find(t.Tab)?.Href == t.Page), Is.True);
            });
        }

        void Groups_ShouldBeInOrderSettingsInfraRightsLog()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AdministrationMenu.Groups.Select(g => g.Label), Is.EqualTo(new[] { "Paramètres", "Infra", "Droits", "Configuration", "Log" }));
                var modules = global::Entities.Modules.ModuleCatalog.AdministrationPages.Select(p => p.Page.Href).ToHashSet(StringComparer.Ordinal);
                Assert.That(AdministrationMenu.Groups.Select(g => g.Entries.Select(e => e.Href).Where(h => !modules.Contains(h)).ToArray()), Is.EqualTo(new[]
                {
                    new[] { "/settings", "/integrations", "/modules" },
                    new[] { "/infrastructure", "/certificates", "/wilco-state" },
                    new[] { "/rights" },
                    new[] { "/configuration" },
                    new[] { "/audit", "/trash" }
                }));
            });
        }

        void For_WhenOnlyPilotageCosts_ShouldOpenTheSettingsPageOnly()
        {
            var rights = new EffectiveAccessDto
            {
                PrincipalId = "user:dg", Roles = [UserRoles.WilcoPilotage, UserRoles.Of(Capabilities.PilotageCosts)]
            };
            var access = Session(rights, [.. rights.Roles]);

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationMenu.For(access).SelectMany(g => g.Entries).Select(e => e.Href), Is.EqualTo(new[] { "/settings" }),
                    "la page Paramètres, réduite au groupe Pilotage");
                Assert.That(AdministrationMenu.Home(access), Is.EqualTo("/settings"));
            });
        }

        void PaletteAdministration_WhenAdmin_ShouldListPagesThenTheirTabsInMenuOrderUnderAdministration()
        {
            var entries = PaletteCatalog.Administration(Admin);
            var modules = global::Entities.Modules.ModuleCatalog.AdministrationPages.Select(p => p.Page.Href).ToHashSet(StringComparer.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.Href).Where(h => !modules.Contains(h)), Is.EqualTo(new[] { "/administration", "/settings" }
                    .Concat(SettingGroups.All.Select(PaletteCatalog.SettingsGroupHref))
                    .Concat(new[] { "/integrations", "/integrations?tab=journal", "/modules", "/infrastructure", "/infrastructure?tab=pbs", "/infrastructure?tab=token", "/certificates", "/wilco-state", "/rights", "/configuration", "/audit", "/trash" })));
                Assert.That(entries.Select(e => e.Kind), Is.All.EqualTo("Administration"));
                Assert.That(entries.All(e => e.Manage && (e.Roles is not null || e.Href == AdministrationMenu.BasePath)), Is.True);
                Assert.That(entries[1].Label, Is.EqualTo("Paramètres"));
            });
        }

        void Home_WhenOnlyOnePageOrNone_ShouldOpenThatPageOrNothing()
        {
            AdministrationGroup[] one = [new("Log", [Entry("/e", UserRoles.ReadAudit)])];

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationMenu.Home(one), Is.EqualTo("/e"), "une seule page : pas de chiffres clés, la page elle-même");
                Assert.That(AdministrationMenu.HasOverview(one), Is.False);
                Assert.That(AdministrationMenu.Home([]), Is.Null);
                Assert.That(AdministrationMenu.HasOverview([]), Is.False);
            });
        }

        void ReadAudit_WhenOnlyMaintainingNodes_ShouldNotShowTheAuditLinks()
        {
            // The "Who changed what?" links (datacenter page) are only shown with ReadAudit; maintaining the nodes does not give access to them.
            Assert.Multiple(() =>
            {
                Assert.That(Session(null, UserRoles.Proxmox).InAny(UserRoles.ReadAudit), Is.False);
                Assert.That(Session(null, UserRoles.DevOps).InAny(UserRoles.ReadAudit), Is.True);
            });
        }

        void For_WhenViewingAsAdmin_ShouldShowNothing()
        {
            // "View as" is read only: no menu, no button, even when the viewed person is themselves an admin.
            var access = UiAccess.Of(role => role == UserRoles.DevOps, _AdminRights with { ViewAs = true }, viewingAs: true);

            Assert.Multiple(() =>
            {
                Assert.That(access.InAny(UserRoles.ManageSettings), Is.True);
                Assert.That(AdministrationMenu.For(access), Is.Empty);
                Assert.That(AdministrationMenu.Home(access), Is.Null);
            });
        }

        void For_WhenViewAsGivenAlone_ShouldOfferTheRightsPage()
        {
            // "View as" alone: the Permissions page opens read only, to choose the person.
            var access = Session(new EffectiveAccessDto { PrincipalId = "user:1" }, UserRoles.Of(Capabilities.ViewAs));

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationMenu.For(access).SelectMany(g => g.Entries).Select(e => e.Href), Is.EqualTo(new[] { "/rights" }));
                Assert.That(AdministrationMenu.Home(access), Is.EqualTo("/rights"));
            });
        }

        void For_WhenReadOnlyInfrastructureRole_ShouldShowNothing()
        {
            // Read only (Support): web links are in the Infrastructure area, not in the administration.
            var access = Session(new EffectiveAccessDto { PrincipalId = "entra-id", Roles = [.. FunctionCatalog.DefaultFunctions(Profiles.LectureInfra).Select(UserRoles.Of)] }, UserRoles.Support);

            Assert.Multiple(() =>
            {
                Assert.That(access.InAny(UserRoles.ReadInventory), Is.True);
                Assert.That(AdministrationMenu.For(access), Is.Empty);
            });
        }

        void For_WhenAdmin_ShouldShowEveryGroupAndPageInOrder()
        {
            var menu = AdministrationMenu.For(Admin);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Select(g => g.Label), Is.EqualTo(AdministrationMenu.Groups.Select(g => g.Label)));
                Assert.That(menu.SelectMany(g => g.Entries), Is.EqualTo(AdministrationMenu.Groups.SelectMany(g => g.Entries)));
            });
        }

        void For_WhenTheModulesAreClosed_ShouldLeaveOnlyTheirPageOut()
        {
            // Closed is what an access says when nobody opened them.
            var closed = UiAccess.Of(role => role == UserRoles.DevOps, _AdminRights, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationMenu.For(Admin).SelectMany(g => g.Entries).Except(AdministrationMenu.For(closed).SelectMany(g => g.Entries)).Select(e => e.Href),
                    Is.EqualTo(new[] { "/modules" }));
                Assert.That(PaletteCatalog.For(closed).Select(e => e.Href), Has.None.StartsWith("/modules"));
            });
        }

        void For_WhenDeveloper_ShouldShowNothing()
        {
            var access = Session(_DeveloperRights, UserRoles.WilcoLabo);

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationMenu.For(access), Is.Empty);
                Assert.That(AdministrationMenu.Home(access), Is.Null);
            });
        }

        void PaletteAdministration_WhenViewingAsOrWithoutAdministration_ShouldBeEmpty()
        {
            var viewingAs = UiAccess.Of(role => role == UserRoles.DevOps, _AdminRights with { ViewAs = true }, viewingAs: true);

            Assert.Multiple(() =>
            {
                Assert.That(PaletteCatalog.Administration(viewingAs), Is.Empty);
                Assert.That(PaletteCatalog.Administration(Session(_DeveloperRights, UserRoles.WilcoLabo)), Is.Empty);
            });
        }

        void Home_WhenAdmin_ShouldOpenTheAdministrationPage() => Assert.That(AdministrationMenu.Home(Admin), Is.EqualTo("/administration"));
    }
}
