using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Core of the Administration page: modified settings, audit log banner, latest changes and role pill.
/// </summary>
[TestFixture]
public sealed class AdministrationOverviewTests
{
    private static SettingDto Setting(string key, string value, string defaultValue, SettingSource source) => new()
    {
        Key = key, Group = "g", Label = key, Default = defaultValue, Value = value, Source = source
    };

    private static AuditSummaryDto Summary(int denied = 0, long entries = 1248) => new()
    {
        Days = 7, Entries = entries, Hours = 24, AccessDenied = denied, DeniedUsers = ["karim.benali@example.com", "lea@example.com", "marc@example.com"],
        DeniedDatacenters = ["Metz"]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RoleBadge_WhenRolesAndScopes_ShouldNameTwoRolesAndThePerimeter", RoleBadge_WhenRolesAndScopes_ShouldNameTwoRolesAndThePerimeter),
            ("AuditBanner_WhenEntriesAndRefusals_ShouldSayEventsOverTheDaysAndTheRefusalsOnlyIfAny", AuditBanner_WhenEntriesAndRefusals_ShouldSayEventsOverTheDaysAndTheRefusalsOnlyIfAny),
            ("ModifiedSettings_WhenSavedValuesDifferOrNot_ShouldCountOnlyThoseThatDifferFromTheDefault", ModifiedSettings_WhenSavedValuesDifferOrNot_ShouldCountOnlyThoseThatDifferFromTheDefault),
            ("MergeChanges_WhenSameChangeFollows_ShouldKeepOnlyTheMostRecent", MergeChanges_WhenSameChangeFollows_ShouldKeepOnlyTheMostRecent),
            ("ModifiedSettings_WhenTheDemoSetThem_ShouldCountOnlyThoseChangedBySomeone", ModifiedSettings_WhenTheDemoSetThem_ShouldCountOnlyThoseChangedBySomeone),
            ("IsChange_WhenAction_ShouldKeepOnlyAdministrationChanges", IsChange_WhenAction_ShouldKeepOnlyAdministrationChanges),
            ("DeniedHref_WhenRefusalsCountedOverHours_ShouldOpenTheJournalOnTheSamePeriod", DeniedHref_WhenRefusalsCountedOverHours_ShouldOpenTheJournalOnTheSamePeriod));

        void RoleBadge_WhenRolesAndScopes_ShouldNameTwoRolesAndThePerimeter()
        {
            var admin = new EffectiveAccessDto
            {
                PrincipalId = "user:am", Profiles = [Profiles.AdminInfra], Grants = [new AccessGrant(Capabilities.SettingsManage, ScopeType.All, null, null)]
            };
            var consultant = new EffectiveAccessDto
            {
                PrincipalId = "user:sl", Profiles = ["consultant", "support", "dev"],
                RoleNames = new Dictionary<string, string> { ["consultant"] = "Consultant", ["support"] = "Support client", ["dev"] = "Développeur" },
                Grants = [new AccessGrant(Capabilities.ClientsView, ScopeType.Client, "boreal", "Boréal"), new AccessGrant(Capabilities.ClientsView, ScopeType.Client, "citadelle", "Citadelle")]
            };

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationOverview.RoleBadge(admin), Does.Contain("Admin infra"));
                Assert.That(AdministrationOverview.RoleBadge(consultant), Does.Contain("Consultant").And.Contain("2 périmètres"));
                Assert.That(AdministrationOverview.RoleBadge(null), Is.Null);
            });
        }

        void AuditBanner_WhenEntriesAndRefusals_ShouldSayEventsOverTheDaysAndTheRefusalsOnlyIfAny()
        {
            var quiet = AdministrationOverview.AuditBanner(Summary(0, 2016));
            var denied = AdministrationOverview.AuditBanner(Summary(4, 2016));
            var one = AdministrationOverview.AuditBanner(Summary(1, 1));

            Assert.Multiple(() =>
            {
                Assert.That(quiet.Events, Does.Match(@"^2\s016 événements sur 7 jours$"), "nombre à la française");
                Assert.That(quiet.Label, Does.Contain("7 jours"));
                Assert.That(quiet.Denied, Is.Null, "pas de refus : rien à dire");
                Assert.That(denied.Denied, Does.Contain("4 accès refusés").And.Contain("24 h"));
                Assert.That(one.Events, Does.StartWith("1").And.Contain("7 jours"));
                Assert.That(one.Denied, Does.StartWith("dont 1").And.Contain("refusé"));
            });
        }

        void ModifiedSettings_WhenSavedValuesDifferOrNot_ShouldCountOnlyThoseThatDifferFromTheDefault()
        {
            SettingDto[] settings =
            [
                Setting("a", "45", "30", SettingSource.Saved), Setting("b", "30", "30", SettingSource.Saved), Setting("c", "5", "5", SettingSource.Default)
            ];

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationOverview.ModifiedSettings(settings), Is.EqualTo(1));
            });
        }

        void MergeChanges_WhenSameChangeFollows_ShouldKeepOnlyTheMostRecent()
        {
            AuditEntryDto Entry(long id, string user, string action, string entity) => new()
            {
                Id = id, UserEmail = user, Action = action, EntityType = AuditEntityTypes.Setting, EntityId = entity
            };

            var merged = AdministrationOverview.MergeChanges([
                Entry(5, "marc.dupuis@example.com", AuditActions.SettingUpdate, "cpu"),
                Entry(4, "MARC.DUPUIS@example.com", AuditActions.SettingUpdate, "cpu"),
                Entry(3, "marc.dupuis@example.com", AuditActions.SettingUpdate, "ram"),
                Entry(2, "julie.martin@example.com", AuditActions.SettingUpdate, "ram"),
                Entry(1, "marc.dupuis@example.com", AuditActions.SettingUpdate, "cpu")
            ]);

            Assert.That(merged.Select(e => e.Id), Is.EqualTo(new long[] { 5, 3, 2, 1 }), "seule une suite se fusionne, pas un retour plus tard");
        }

        void ModifiedSettings_WhenTheDemoSetThem_ShouldCountOnlyThoseChangedBySomeone()
        {
            SettingDto[] settings =
            [
                Setting("osv", "http://fake/osv", "https://api.osv.dev", SettingSource.Saved) with { UpdatedBy = AdministrationOverview.DemoAuthor },
                Setting("arming", "45", "30", SettingSource.Saved) with { UpdatedBy = "bruno" },
                Setting("labo", "5", "60", SettingSource.Saved) with { UpdatedBy = "system" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(AdministrationOverview.ModifiedSettings(settings), Is.EqualTo(2), "réglage de la démo : valeur d'office");
                Assert.That(AdministrationOverview.IsModified(settings[0]), Is.False);
            });
        }

        void IsChange_WhenAction_ShouldKeepOnlyAdministrationChanges()
        {
            var fautes = new List<string>();
            foreach (var (action, entityType, expected) in IsChange_WhenAction_ShouldKeepOnlyAdministrationChangesCases)
            {
                try { Check(action, entityType, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({action}, {entityType}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string action, string entityType, bool expected)
            {
                Assert.That(AdministrationOverview.IsChange(action, entityType), Is.EqualTo(expected));
            }
        }

        void DeniedHref_WhenRefusalsCountedOverHours_ShouldOpenTheJournalOnTheSamePeriod()
        {
            var day = AdministrationOverview.DeniedHref(Summary(4));
            var twoDays = AdministrationOverview.DeniedHref(Summary(4) with { Hours = 25 });
            var hour = AdministrationOverview.DeniedHref(Summary(4) with { Hours = 1 });

            Assert.Multiple(() =>
            {
                Assert.That(day, Is.EqualTo($"/audit?action={Uri.EscapeDataString(AuditActions.AccessDenied)}&days=1"), "24 h : bouton « 24 h » du journal");
                Assert.That(twoDays, Does.EndWith("&days=2"), "25 h : la période couvre tout le compte");
                Assert.That(hour, Does.EndWith("&days=1"), "au moins un jour");
            });
        }

        // <summary>Teams card green (test succeeded) and a failed send in the period: the tile reports the send, not "Teams failed".</summary>
    }

    private static readonly (string action, string entityType, bool expected)[] IsChange_WhenAction_ShouldKeepOnlyAdministrationChangesCases =
    [
        (AuditActions.ViewAsStart, AuditEntityTypes.User, false),
        (AuditActions.SettingUpdate, AuditEntityTypes.Setting, true),
        (AuditActions.RightGrant, AuditEntityTypes.User, true),
        (AuditActions.Update, AuditEntityTypes.PbsServer, true),
        (AuditActions.Update, AuditEntityTypes.VirtualMachine, false),
        (AuditActions.IntegrationTest, AuditEntityTypes.Integration, false),
        (AuditActions.PasswordChange, AuditEntityTypes.User, false),
        (AuditActions.ViewAsStop, AuditEntityTypes.User, false),
    ];
}
