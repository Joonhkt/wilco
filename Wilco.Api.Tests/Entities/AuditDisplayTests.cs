using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AuditDisplayTests
{
    /// <summary>Partners have their entry in the Type filter, their icon and their label.</summary>
    [Test]
    public void EntityTypes_WhenPartner_ShouldBeListedWithIconAndLabel()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AuditEntityTypes.All, Does.Contain(AuditEntityTypes.Partner));
            Assert.That(AuditDisplay.EntityLabel(AuditEntityTypes.Partner), Is.Not.EqualTo(AuditEntityTypes.Partner));
        });
    }

    /// <summary>Every entity type written to the audit is in the Type filter, with its icon and label.</summary>
    [Test]
    public void EntityTypes_WhenEveryConstantIsListed_ShouldAllBeInAll()
    {
        var constants = typeof(AuditEntityTypes).GetFields().Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(constants.Except(AuditEntityTypes.All), Is.Empty, "types absents du filtre Type");
            foreach (var type in constants)
            {
                Assert.That(typeof(Messages).GetProperty("Audit_EntityType_" + type), Is.Not.Null, type + " : libellé dans les deux langues");
                Assert.That(AuditDisplay.EntityIcon(type), Is.Not.EqualTo("bi-question-circle"), type + " : icône");
            }
        });
    }

    /// <summary>Import only checked: never "imported", whatever the language it was written in.</summary>
    [TestCase("vérification seule ; parties : programmations ; fichier de la version 1.0", "Configuration vérifiée")]
    [TestCase("check only; parts: schedules; file from version 1.0", "Configuration vérifiée")]
    [TestCase("parties : programmations ; fichier de la version 1.0", "Configuration importée")]
    [TestCase(null, "Configuration importée")]
    public void EntryLabel_WhenAConfigurationWasOnlyChecked_ShouldNotSayImported(string? details, string expected)
    {
        var entry = Entry() with { Action = AuditActions.ConfigurationImport, EntityType = AuditEntityTypes.Setting, Details = details };

        Assert.Multiple(() =>
        {
            Assert.That((AuditDisplay.EntryLabel(entry), AuditDisplay.ActionLabel(entry)), Is.EqualTo((expected, expected)));
            Assert.That(AuditDisplay.LaunchLine(entry.Action, "Configuration", details), Does.StartWith(expected));
        });
    }

    /// <summary>A task stopped by a signal is "Interrupted" in the list: its task log does not show "Ok".</summary>
    [Test]
    public void TaskOf_WhenInterrupted_ShouldBeWarning()
    {
        var task = AuditDisplay.TaskOf(Entry() with { Upid = PveUpid, TaskStatus = "interrupted by signal" });

        Assert.That(task!.State, Is.EqualTo(TaskState.Warning));
    }

    /// <summary>Its outcome is written as not successful: still "Interrupted" in the list, not "Error".</summary>
    [Test]
    public void Status_WhenInterruptedAndNotSuccessful_ShouldBeInterrupted() =>
        Assert.That(AuditDisplay.Status(Entry() with { Success = false, Upid = PveUpid, TaskStatus = "interrupted by signal" }), Is.EqualTo(AuditEntryStatus.Interrupted));

    private const string PveUpid = "UPID:pve-paris-01:0003A2F1:01B2C3D4:6710F1A5:qmreboot:108:wilco@pve!wilco:";
    private const string PbsUpid = "UPID:pbs-01:00001234:00ABCDEF:00000002:6710F1A5:garbage_collection:store1:root@pam!wilco:";

    // "/audit?action=LocalLogin" then "/audit?user=admin" (same page) kept the "Connection" filter.
    [TestCase("", null, "LocalLogin", "LocalLogin")]
    [TestCase("GuestStart", "LocalLogin", "GuestStop", "GuestStop")]
    [TestCase("LocalLogin", "LocalLogin", null, "")]
    [TestCase("LocalLogin", "LocalLogin", "", "")]
    [TestCase("LocalLogin,GuestStart", "LocalLogin", null, "LocalLogin,GuestStart")]
    [TestCase("GuestStart", "LocalLogin", null, "GuestStart")]
    [TestCase("GuestStart", null, null, "GuestStart")]
    public void LinkFilter_WhenTheNextLinkDropsTheValue_ShouldRemoveOnlyWhatThePreviousLinkSet(string current, string? previous, string? link, string expected)
    {
        var set = current.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

        Assert.That(AuditDisplay.LinkFilter(set, previous, link), Is.EquivalentTo(expected.Split(',', StringSplitOptions.RemoveEmptyEntries)));
    }

    // Wide screen: "admin (admin)" and "Labo (c5bac906493343e5a76c20553a3fa82d)" in the Entity column.
    [TestCase("108", "web-01", "108")]
    [TestCase("admin", "admin", null)]
    [TestCase("Admin", "admin", null)]
    [TestCase("c5bac906493343e5a76c20553a3fa82d", "Labo", null)]
    [TestCase("user:c5bac906493343e5a76c20553a3fa82d", "Marie", null)]
    [TestCase("group:c5bac906493343e5a76c20553a3fa82d", "Équipe", null)]
    [TestCase("user:marie", "Marie", "user:marie")]
    [TestCase("108", null, null)]
    [TestCase("pve-demo1", "Nœud 1", "pve-demo1")]
    public void EntityIdShown_WhenTheIdSaysNothingMoreThanTheName_ShouldBeHidden(string id, string? name, string? expected) =>
        Assert.That(AuditDisplay.EntityIdShown(Entry() with { EntityId = id, EntityName = name }), Is.EqualTo(expected));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rows_WhenAJobLogsSeveralToolLinesUnderOneCorrelation_ShouldShowOneLineWithTheEnd", Rows_WhenAJobLogsSeveralToolLinesUnderOneCorrelation_ShouldShowOneLineWithTheEnd),
            ("TaskOf_WhenPveUpid_ShouldReadNodeTypeAndTarget", TaskOf_WhenPveUpid_ShouldReadNodeTypeAndTarget),
            ("ActionTone_WhenAction_ShouldGiveItsTone", ActionTone_WhenAction_ShouldGiveItsTone),
            ("OriginLabel_WhenOriginOrNone_ShouldNameItAndCountOldEntriesAsTheScreen", OriginLabel_WhenOriginOrNone_ShouldNameItAndCountOldEntriesAsTheScreen),
            ("Duration_WhenMilliseconds_ShouldBeReadable", Duration_WhenMilliseconds_ShouldBeReadable),
            ("ActionIcon_WhenLifecycleOrVmOperation_ShouldBeTheCommandIcon", ActionIcon_WhenLifecycleOrVmOperation_ShouldBeTheCommandIcon),
            ("TaskOf_WhenPbsUpid_ShouldReadTheExtraFieldAndBePbs", TaskOf_WhenPbsUpid_ShouldReadTheExtraFieldAndBePbs),
            ("EntryLabel_WhenBlockedGiven_ShouldNameTheRole", EntryLabel_WhenBlockedGiven_ShouldNameTheRole),
            ("EntityIconAndLabel_WhenEachKnownType_ShouldBeDefinedAndInFrench", EntityIconAndLabel_WhenEachKnownType_ShouldBeDefinedAndInFrench),
            ("ActionLabel_WhenEachKnownAction_ShouldGiveAShortFrenchLabel", ActionLabel_WhenEachKnownAction_ShouldGiveAShortFrenchLabel),
            ("ActionsLabelled_WhenSearchIsInTheDisplayedLabel_ShouldFindTheAction", ActionsLabelled_WhenSearchIsInTheDisplayedLabel_ShouldFindTheAction),
            ("LaboJobTitle_WhenTheEntityIsAFrenchLaboJobTitle_ShouldBeWrittenInTheLanguageOfTheReader", LaboJobTitle_WhenTheEntityIsAFrenchLaboJobTitle_ShouldBeWrittenInTheLanguageOfTheReader),
            ("ActionLabel_WhenAdminRequest_ShouldNotSayRemovalForEveryGesture", ActionLabel_WhenAdminRequest_ShouldNotSayRemovalForEveryGesture),
            ("EntryLabel_WhenJobEnd_ShouldSayToolEnded", EntryLabel_WhenJobEnd_ShouldSayToolEnded),
            ("EntryLabel_WhenCreationTokenRefused_ShouldNotSayItWasSet", EntryLabel_WhenCreationTokenRefused_ShouldNotSayItWasSet),
            ("Counter_ShouldGiveLoadedOverTotal", Counter_ShouldGiveLoadedOverTotal),
            ("Counter_WhenJobEntriesAreGrouped_ShouldCountTheRowsShown", Counter_WhenJobEntriesAreGrouped_ShouldCountTheRowsShown),
            ("TaskError_WhenEntrySucceededOrFailedWithoutTask_ShouldBeNull", TaskError_WhenEntrySucceededOrFailedWithoutTask_ShouldBeNull),
            ("TaskOf_WhenNoUpidOrNoDatacenter_ShouldBeNull", TaskOf_WhenNoUpidOrNoDatacenter_ShouldBeNull),
            ("IsProtectionRemoval_ShouldTellTheRemovalFromTheSetting", IsProtectionRemoval_ShouldTellTheRemovalFromTheSetting),
            ("ShortCorrelation_ShouldKeepTheStartOfALongIdentifier", ShortCorrelation_ShouldKeepTheStartOfALongIdentifier),
            ("""RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName ("Bloqué sur tout", "Bloqué")""", () => RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName("Bloqué sur tout", "Bloqué")),
            ("""RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName ("Bloqué (Bloque) sur All", "Bloqué")""", () => RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName("Bloqué (Bloque) sur All", "Bloqué")),
            ("""RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName ("Astreinte nuit (astreinte-nuit) sur Paris DC1", "Astreinte nuit")""", () => RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName("Astreinte nuit (astreinte-nuit) sur Paris DC1", "Astreinte nuit")),
            ("""RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName ("Lecture infra sur le pool web", "Lecture infra")""", () => RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName("Lecture infra sur le pool web", "Lecture infra")),
            ("ActionIcon_WhenEachKnownAction_ShouldGiveABootstrapIcon", ActionIcon_WhenEachKnownAction_ShouldGiveABootstrapIcon),
            ("TaskError_WhenTaskFailed_ShouldGiveItsIssue", TaskError_WhenTaskFailed_ShouldGiveItsIssue),
            ("Status_WhenEntryFailed_ShouldBeError", Status_WhenEntryFailed_ShouldBeError),
            ("Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue (null, AuditEntryStatus.Ok)", () => Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue(null, AuditEntryStatus.Ok)),
            ("""Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue ("OK", AuditEntryStatus.Ok)""", () => Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue("OK", AuditEntryStatus.Ok)),
            ("""Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue ("Running", AuditEntryStatus.Running)""", () => Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue("Running", AuditEntryStatus.Running)),
            ("""Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue ("WARNINGS: 2", AuditEntryStatus.Warning)""", () => Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue("WARNINGS: 2", AuditEntryStatus.Warning)),
            ("""Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue ("interrupted by signal", AuditEntryStatus.Interrupted)""", () => Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue("interrupted by signal", AuditEntryStatus.Interrupted)),
            ("ExactDuration_ShouldGroupThousands", ExactDuration_ShouldGroupThousands),
            ("ActionIcon_WhenPbsDeletion_ShouldBeTheDeleteIcon (AuditActions.PbsGroupDelete)", () => ActionIcon_WhenPbsDeletion_ShouldBeTheDeleteIcon(AuditActions.PbsGroupDelete)),
            ("ActionIcon_WhenPbsDeletion_ShouldBeTheDeleteIcon (AuditActions.PbsSnapshotDelete)", () => ActionIcon_WhenPbsDeletion_ShouldBeTheDeleteIcon(AuditActions.PbsSnapshotDelete)),
            ("""RightDetails_WhenCustomRole_ShouldKeepItsIdAfterItsName (ScopeType.Datacenter, "Paris DC1", "Astreinte (astreinte) sur Paris DC1")""", () => RightDetails_WhenCustomRole_ShouldKeepItsIdAfterItsName(ScopeType.Datacenter, "Paris DC1", "Astreinte (astreinte) sur Paris DC1")),
            ("""RightDetails_WhenCustomRole_ShouldKeepItsIdAfterItsName (ScopeType.Labo, null, "Astreinte (astreinte) sur le labo")""", () => RightDetails_WhenCustomRole_ShouldKeepItsIdAfterItsName(ScopeType.Labo, null, "Astreinte (astreinte) sur le labo")),
            ("""RightDetails_WhenCustomRole_ShouldKeepItsIdAfterItsName (ScopeType.Vm, "108", "Astreinte (astreinte) sur la VM 108")""", () => RightDetails_WhenCustomRole_ShouldKeepItsIdAfterItsName(ScopeType.Vm, "108", "Astreinte (astreinte) sur la VM 108")));

        void Rows_WhenAJobLogsSeveralToolLinesUnderOneCorrelation_ShouldShowOneLineWithTheEnd()
        {
            AuditEntryDto Tool(long id, string details, long duration = 0) => Entry() with
            {
                Id = id, Action = AuditActions.RunTool, EntityType = AuditEntityTypes.Job, EntityId = "job-1", CorrelationId = "c38311bf", Details = details,
                DurationMs = duration
            };
            AuditEntryDto[] entries =
            [
                Tool(5, "Sites Ceph : fin du job, réussi", 35_000),
                Tool(4, "Sites Ceph : sous-tâche 2 réussie"),
                Entry() with { Id = 3, Action = AuditActions.CephSites, CorrelationId = "c38311bf" },
                Tool(2, "Sites Ceph : sous-tâche 1 réussie"),
                Tool(1, "Sites Ceph : lancé"),
                Tool(0, "Autre job") with { EntityId = "job-2", CorrelationId = "aaaa" }
            ];

            var rows = AuditDisplay.Rows(entries);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Entry.Id), Is.EqualTo(new long[] { 5, 3, 0 }), "une ligne par job, à la place de la plus récente");
                Assert.That(rows[0].Entry.DurationMs, Is.EqualTo(35_000));
                Assert.That(rows[0].Grouped.Select(e => e.Id), Is.EqualTo(new long[] { 5, 4, 2, 1 }));
                Assert.That(rows[1].Grouped, Has.Count.EqualTo(1));
                Assert.That(entries.Where(AuditDisplay.IsJobStart).Select(e => e.Id), Is.EqualTo(new long[] { 4, 2, 1, 0 }), "tout sauf la fin du job et les gestes (page d'opération)");
            });

            // "Skip" is an action, not a launch; the task it stops is not a failure.
            var pass = Tool(9, "Déplacer : tâche arrêtée") with { DetailParts = """[{"k":"AuditText_Job_PassStop","a":["UPID:pve:1"]}]""" };
            var stopped = Entry() with { Upid = "UPID:pve:1" };
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.IsJobGesture(pass) && !AuditDisplay.IsJobStart(pass), Is.True);
                Assert.That(AuditDisplay.PassedTask([pass], stopped), Is.True);
                Assert.That(AuditDisplay.PassGestureOf([pass], stopped), Is.SameAs(pass), "l'heure de l'interruption est celle du geste");
                Assert.That(AuditDisplay.PassedTask([pass], stopped with { Upid = "UPID:pve:2" }), Is.False, "une autre tâche reste en échec");
            });
        }

        void TaskOf_WhenPveUpid_ShouldReadNodeTypeAndTarget()
        {
            var task = AuditDisplay.TaskOf(Entry() with { Upid = PveUpid, TaskStatus = "Running" });

            Assert.That(task, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(task!.Node, Is.EqualTo("pve-paris-01"));
                Assert.That(task.Type, Is.EqualTo("qmreboot"));
                Assert.That(task.TargetId, Is.EqualTo("108"));
                Assert.That(task.ProxmoxUser, Is.EqualTo("wilco@pve!wilco"));
                Assert.That(task.DatacenterId, Is.EqualTo("dc-paris"));
                Assert.That(task.DatacenterName, Is.EqualTo("Paris DC1"));
                Assert.That(task.EndpointKind, Is.EqualTo(EndpointKind.Pve));
                Assert.That(task.State, Is.EqualTo(TaskState.Running));
                Assert.That(task.Description, Is.EqualTo("Redémarrage web-front-01"), "titre en français, jamais le code de l'action");
            });
        }

        void ActionTone_WhenAction_ShouldGiveItsTone()
        {
            var fautes = new List<string>();
            foreach (var (action, expected) in ActionTone_WhenAction_ShouldGiveItsToneCases)
            {
                try { Check(action, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({action}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string action, AuditTone expected)
            {
                Assert.That(AuditDisplay.ActionTone(action), Is.EqualTo(expected));
            }
        }

        void Duration_WhenMilliseconds_ShouldBeReadable()
        {
            var fautes = new List<string>();
            foreach (var (milliseconds, running, expected) in Duration_WhenMilliseconds_ShouldBeReadableCases)
            {
                try { Check(milliseconds, running, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({milliseconds}, {running}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(long milliseconds, bool running, string expected)
            {
                Assert.That(AuditDisplay.Duration(milliseconds, running), Is.EqualTo(expected));
            }
        }

        void ActionIcon_WhenLifecycleOrVmOperation_ShouldBeTheCommandIcon()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.ActionIcon(AuditActions.Start), Is.EqualTo(CommandIcons.Start));
                Assert.That(AuditDisplay.ActionIcon(AuditActions.Shutdown), Is.EqualTo(CommandIcons.Shutdown));
                Assert.That(AuditDisplay.ActionIcon(AuditActions.Reboot), Is.EqualTo(CommandIcons.Reboot));
                Assert.That(AuditDisplay.ActionIcon(AuditActions.Migrate), Is.EqualTo(CommandIcons.Migrate));
                Assert.That(AuditDisplay.ActionIcon(AuditActions.Console), Is.EqualTo(CommandIcons.Console));
                Assert.That(AuditDisplay.ActionIcon(AuditActions.HaAdd), Is.EqualTo(CommandIcons.HaApply));
                Assert.That(AuditDisplay.ActionIcon(AuditActions.Suspend), Is.EqualTo(CommandIcons.Suspend));
            });
        }

        void TaskOf_WhenPbsUpid_ShouldReadTheExtraFieldAndBePbs()
        {
            var task = AuditDisplay.TaskOf(Entry() with { Upid = PbsUpid, TaskStatus = "OK", EntityType = AuditEntityTypes.PbsServer });

            Assert.That(task, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(task!.Node, Is.EqualTo("pbs-01"));
                Assert.That(task.Type, Is.EqualTo("garbage_collection"));
                Assert.That(task.TargetId, Is.EqualTo("store1"));
                Assert.That(task.EndpointKind, Is.EqualTo(EndpointKind.Pbs));
                Assert.That(task.State, Is.EqualTo(TaskState.Ok));
            });
        }

        void EntryLabel_WhenBlockedGiven_ShouldNameTheRole()
        {
            // The label of a granted role names the role ("Bloqué (Bloque) sur All"), without having to expand the detail.
            var given = Entry() with { Action = AuditActions.RightGrant, Details = AuditDisplay.RightDetails("Bloqué", Profiles.Bloque, true, ScopeType.All, null) };
            var other = Entry() with { Action = AuditActions.RightGrant, Details = null };

            Assert.Multiple(() =>
            {
                Assert.That(given.Details, Is.EqualTo("Bloqué sur tout"));
                Assert.That(AuditDisplay.EntryLabel(given), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Audit_Action_RightGrantRole, "Bloqué")));
                Assert.That(AuditDisplay.EntryLabel(other), Is.EqualTo(Messages.Audit_Action_RightGrant), "sans détail : le libellé d'avant");
                Assert.That(AuditDisplay.RoleOf(Entry()), Is.Null, "une autre action n'a pas de rôle");
            });
        }

        void EntityIconAndLabel_WhenEachKnownType_ShouldBeDefinedAndInFrench()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditEntityTypes.All.Select(AuditDisplay.EntityIcon), Has.All.StartsWith("bi-").And.None.EqualTo("bi-question-circle"));
                Assert.That(AuditEntityTypes.All.Select(AuditDisplay.EntityLabel), Is.Unique);
                Assert.That(AuditDisplay.EntityLabel(AuditEntityTypes.VirtualMachine), Is.EqualTo("VM"));
                Assert.That(AuditDisplay.EntityLabel(AuditEntityTypes.Container), Is.EqualTo("Conteneur"));
                Assert.That(AuditDisplay.EntityLabel(AuditEntityTypes.Node), Is.EqualTo("Nœud"));
                Assert.That(AuditDisplay.EntityLabel("Autre"), Is.EqualTo("Autre"), "type inconnu : son nom technique");
            });
        }

        void ActionsLabelled_WhenSearchIsInTheDisplayedLabel_ShouldFindTheAction()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.ActionsLabelled("demarr"), Does.Contain(AuditActions.Start), "casse et accents ignorés");
                Assert.That(AuditDisplay.ActionsLabelled("Mot de passe"), Is.Not.Empty);
                Assert.That(AuditDisplay.ActionsLabelled("  "), Is.Empty);
            });
        }

        void ActionLabel_WhenEachKnownAction_ShouldGiveAShortFrenchLabel()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditActions.All.Where(a => Messages.ResourceManager.GetString("Audit_Action_" + a, CultureInfo.InvariantCulture) is not { Length: > 0 }
                                                       && global::Entities.Modules.ModuleCatalog.AuditAction(a) is null), Is.Empty,
                    "chaque action a son libellé");
                Assert.That(AuditDisplay.ActionLabel(AuditActions.HealthIgnore), Is.EqualTo("Alerte ignorée"));
                Assert.That(AuditDisplay.ActionLabel(AuditActions.Start), Is.EqualTo("Démarrage"));
                Assert.That(AuditDisplay.ActionLabel(AuditActions.PersonalSshKey), Is.EqualTo("Clé SSH personnelle"), "pas « de l'équipe »");
                Assert.That(AuditDisplay.ActionLabel("Inconnue"), Is.EqualTo("Inconnue"), "action inconnue : son code");
                Assert.That(AuditDisplay.LaunchLine(AuditActions.Firewall, "Labo", "alias t2 = 10.0.0.1 ajouté"), Does.EndWith("Labo : alias t2 = 10.0.0.1 ajouté"),
                    "un geste de pare-feu nomme l'objet touché");
                Assert.That(AuditDisplay.LaunchLine(AuditActions.Start, "web-01", "détail"), Is.EqualTo("Démarrage web-01"), "les autres gestes gardent leur ligne");
            });
        }

        void LaboJobTitle_WhenTheEntityIsAFrenchLaboJobTitle_ShouldBeWrittenInTheLanguageOfTheReader()
        {
            // "Labo : suppression de X" stayed French in the English log.
            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render(Languages.English, () => AuditDisplay.LaboJobTitle("Supprimer vm-test-1")), Is.EqualTo("Delete vm-test-1").And.Contain("vm-test-1"));
                Assert.That(LanguageScope.Render(Languages.English, () => AuditDisplay.LaboJobTitle("Prendre le snapshot « avant » de web (lab)")), Is.EqualTo("Take snapshot \"avant\" of web (lab)"));
                Assert.That(LanguageScope.Render(Languages.French, () => AuditDisplay.LaboJobTitle("Créer lab-1")), Is.EqualTo("Créer lab-1"));
                Assert.That(AuditDisplay.LaboJobTitle("vm-test-2 (108)"), Is.EqualTo("vm-test-2 (108)"), "un autre nom reste tel quel");
                Assert.That(AuditDisplay.LaboJobTitle(null), Is.Null);
                Assert.That(LanguageScope.Render(Languages.English, () => AuditDisplay.EntityName(Entry() with
                    {
                        EntityType = AuditEntityTypes.Job, EntityName = "Déplacer les disques vers ceph-test2"
                    })), Is.EqualTo("Move the disks to ceph-test2"), "titre de job gardé en français, rendu en anglais");
            });
        }

        void ActionLabel_WhenAdminRequest_ShouldNotSayRemovalForEveryGesture()
        {
            // A request can give admin, remove it, create an account or reset: a neutral label.
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.ActionLabel(AuditActions.RightRevokeRequest), Is.EqualTo("Demande de geste d'admin"));
                Assert.That(AuditDisplay.ActionLabel(AuditActions.RightRevokeConfirm), Is.EqualTo("Demande d'admin confirmée"));
                Assert.That(AuditDisplay.ActionLabel(AuditActions.RightRevokeRefuse), Is.EqualTo("Demande d'admin refusée ou annulée"));
                Assert.That(AuditDisplay.ActionLabel(AuditActions.RightRevokeExpire), Is.EqualTo("Demande d'admin expirée"));
            });
        }

        void EntryLabel_WhenJobEnd_ShouldSayToolEnded()
        {
            var launch = Entry() with { Action = AuditActions.RunTool, EntityType = AuditEntityTypes.Job, Details = "evacuate : 3 étape(s), 2 à la fois" };
            var end = launch with { Details = "evacuate : fin du job, OK (3/3 étape(s), 0 en échec)" };
            var skip = launch with { DetailParts = """[{"k":"AuditText_Job_Pass"}]""" };

            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.EntryLabel(launch), Is.EqualTo("Outil lancé"));
                Assert.That(AuditDisplay.EntryLabel(skip), Is.EqualTo("Intervention sur une opération"), "« Passer » n'a rien lancé");
                Assert.That(AuditDisplay.EntryLabel(end), Is.EqualTo("Outil terminé"), "pas un second « Outil lancé »");
                Assert.That(AuditDisplay.EntryLabel(Entry()), Is.EqualTo(AuditDisplay.ActionLabel(AuditActions.Reboot)));
            });
        }

        void EntryLabel_WhenCreationTokenRefused_ShouldNotSayItWasSet()
        {
            // The refused fake token showed "Account creation token set" (red icon, detail in failure).
            var ok = Entry() with { Action = AuditActions.ProxmoxIdentityToken, Success = true };
            var refused = ok with { Success = false };
            var otherRefused = Entry() with { Action = AuditActions.Reboot, Success = false };

            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.EntryLabel(ok), Is.EqualTo("Jeton de création des comptes posé"));
                Assert.That(AuditDisplay.EntryLabel(refused), Is.EqualTo("Jeton de création refusé par Proxmox (rien posé)"));
                Assert.That(AuditDisplay.EntryLabel(otherRefused), Is.EqualTo(AuditDisplay.ActionLabel(AuditActions.Reboot)), "sans libellé d'échec : le libellé de l'action");
                Assert.That(LanguageScope.Render(Languages.English, () => AuditDisplay.EntryLabel(refused)), Is.EqualTo("Creation token refused by Proxmox (nothing set)"));
            });
        }

        void Counter_ShouldGiveLoadedOverTotal()
        {
            static string Plain(string text) => text.Replace(' ', ' ').Replace(' ', ' ');

            Assert.Multiple(() =>
            {
                Assert.That(Plain(AuditDisplay.Counter(100, 482, false)), Is.EqualTo("100 / 482"));
                Assert.That(Plain(AuditDisplay.Counter(100, 10_000, true)), Is.EqualTo("100 / 10 000+"));
                Assert.That(Plain(AuditDisplay.Counter(1_200, null, false)), Is.EqualTo("1 200"), "total inconnu : les entrées chargées");
            });
        }

        void Counter_WhenJobEntriesAreGrouped_ShouldCountTheRowsShown()
        {
            static string Plain(string text) => text.Replace(' ', ' ').Replace(' ', ' ');

            Assert.Multiple(() =>
            {
                Assert.That(Plain(AuditDisplay.Counter(4, 3, 4, false)), Is.EqualTo("3 / 3"), "4 entrées dont 2 d'un même job : 3 lignes");
                Assert.That(Plain(AuditDisplay.Counter(100, 90, 482, false)), Is.EqualTo("90 / 472"));
                Assert.That(Plain(AuditDisplay.Counter(4, 3, null, false)), Is.EqualTo("3"));
            });
        }

        void TaskError_WhenEntrySucceededOrFailedWithoutTask_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.TaskError(Entry() with { TaskStatus = "OK" }), Is.Null);
                Assert.That(AuditDisplay.TaskError(Entry() with { Success = false }), Is.Null, "refus ou échec sans tâche : les détails disent pourquoi");
                Assert.That(AuditDisplay.TaskError(Entry() with { Success = false, TaskStatus = "Running" }), Is.Null);
            });
        }

        void TaskOf_WhenNoUpidOrNoDatacenter_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.TaskOf(Entry()), Is.Null);
                Assert.That(AuditDisplay.TaskOf(Entry() with { Upid = "pas un UPID" }), Is.Null);
                Assert.That(AuditDisplay.TaskOf(Entry() with { Upid = PveUpid, DatacenterId = null }), Is.Null);
            });
        }

        void IsProtectionRemoval_ShouldTellTheRemovalFromTheSetting() =>
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.IsProtectionRemoval(AuditActions.GuestProtection, "protection=0"), Is.True);
                Assert.That(AuditDisplay.IsProtectionRemoval(AuditActions.GuestProtection, "protection=1"), Is.False);
                Assert.That(AuditDisplay.IsProtectionRemoval(AuditActions.Reboot, "protection=0"), Is.False);
            });

        void ShortCorrelation_ShouldKeepTheStartOfALongIdentifier()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.ShortCorrelation("7f3a2b91c04e4f6b8a1d2e3f4a5b6c7d"), Is.EqualTo("7f3a2b91"));
                Assert.That(AuditDisplay.ShortCorrelation("sem-4812"), Is.EqualTo("sem-4812"));
            });
        }

        void RoleOf_WhenRightGrantedOrRevoked_ShouldGiveTheRoleName(string details, string expected)
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.RoleOf(Entry() with { Action = AuditActions.RightGrant, Details = details }), Is.EqualTo(expected));
                Assert.That(AuditDisplay.RoleOf(Entry() with { Action = AuditActions.RightRevoke, Details = details }), Is.EqualTo(expected));
            });
        }

        void ActionIcon_WhenEachKnownAction_ShouldGiveABootstrapIcon()
        {
            Assert.That(AuditActions.All.Select(AuditDisplay.ActionIcon), Has.All.StartsWith("bi-"));
            Assert.That(AuditDisplay.ActionIcon("Inconnue"), Does.StartWith("bi-"));
        }

        void TaskError_WhenTaskFailed_ShouldGiveItsIssue()
        {
            var entry = Entry() with { Success = false, Upid = PveUpid, TaskStatus = "VM is locked (backup)" };

            Assert.That(AuditDisplay.TaskError(entry), Is.EqualTo("VM is locked (backup)"));
        }

        void Status_WhenEntryFailed_ShouldBeError()
        {
            Assert.That(AuditDisplay.Status(Entry() with { Success = false, TaskStatus = "Running" }), Is.EqualTo(AuditEntryStatus.Error));
        }

        void Status_WhenEntrySucceeded_ShouldFollowTheTaskIssue(string? taskStatus, AuditEntryStatus expected)
        {
            Assert.That(AuditDisplay.Status(Entry() with { TaskStatus = taskStatus }), Is.EqualTo(expected));
        }

        void ExactDuration_ShouldGroupThousands()
        {
            Assert.That(AuditDisplay.ExactDuration(65_012).Replace(' ', ' ').Replace(' ', ' '), Is.EqualTo("65 012 ms"));
        }

        void ActionIcon_WhenPbsDeletion_ShouldBeTheDeleteIcon(string action) =>
            Assert.That(AuditDisplay.ActionIcon(action), Is.EqualTo(CommandIcons.Delete));

        void RightDetails_WhenCustomRole_ShouldKeepItsIdAfterItsName(ScopeType scope, string? label, string expected) =>
            Assert.That(AuditDisplay.RightDetails("Astreinte", "astreinte", false, scope, label), Is.EqualTo(expected));
    }

    private static void OriginLabel_WhenOriginOrNone_ShouldNameItAndCountOldEntriesAsTheScreen() =>
        Assert.Multiple(() =>
        {
            Assert.That(AuditDisplay.OriginLabel(AuditOrigins.Token), Is.EqualTo("Clé API/MCP"));
            Assert.That(AuditDisplay.OriginLabel(AuditOrigins.Mcp), Is.EqualTo("MCP"));
            Assert.That(AuditDisplay.OriginLabel(null), Is.EqualTo(AuditDisplay.OriginLabel(AuditOrigins.Ui)), "une entrée d'avant compte comme l'écran");
        });

    private static readonly (string action, AuditTone expected)[] ActionTone_WhenAction_ShouldGiveItsToneCases =
    [
        (AuditActions.Start, AuditTone.Success),
        (AuditActions.HaAdd, AuditTone.Success),
        (AuditActions.Migrate, AuditTone.Warning),
        (AuditActions.Shutdown, AuditTone.Warning),
        (AuditActions.Stop, AuditTone.Danger),
        (AuditActions.PbsGroupDelete, AuditTone.Danger),
        (AuditActions.PbsSnapshotDelete, AuditTone.Danger),
        (AuditActions.AccessDenied, AuditTone.Danger),
        (AuditActions.Console, AuditTone.Info),
        (AuditActions.Suspend, AuditTone.Info),
    ];

    private static readonly (long milliseconds, bool running, string expected)[] Duration_WhenMilliseconds_ShouldBeReadableCases =
    [
        (0L, false, "—"),
        (350L, false, "350 ms"),
        (1_000L, false, "1 s"),
        (48_400L, false, "48 s"),
        (132_000L, false, "2 min"),
        (65_012L, false, "1 min"),
        (3_900_000L, false, "1h05"),
        (132_000L, true, "—"),
    ];

    [TestCase(AuditEntryStatus.Running, "bi-arrow-repeat", "En cours")]
    [TestCase(AuditEntryStatus.Ok, "bi-check-circle-fill", "OK")]
    [TestCase(AuditEntryStatus.Warning, "bi-exclamation-triangle-fill", "Avertissements")]
    [TestCase(AuditEntryStatus.Error, "bi-x-circle-fill", "Erreur")]
    [TestCase(AuditEntryStatus.Passed, "bi-skip-forward-fill", "Passée")]
    public void StatusIconAndLabel_WhenTheStatusIsGiven_ShouldNameIt(AuditEntryStatus status, string icon, string label) => Assert.Multiple(() =>
    {
        Assert.That(AuditDisplay.StatusIcon(status), Is.EqualTo(icon));
        Assert.That(AuditDisplay.StatusLabel(status), Is.EqualTo(label));
    });

    [TestCase(null, AuditEntryStatus.Ok, "OK")]
    [TestCase("Running", AuditEntryStatus.Running, "En cours")]
    [TestCase("WARNINGS: 2", AuditEntryStatus.Warning, "Avertissements : WARNINGS: 2")]
    [TestCase("VM is locked (backup)", AuditEntryStatus.Error, "Erreur : VM is locked (backup)")]
    public void StatusTitle_WhenTheTaskHasAnOutcome_ShouldAddIt(string? taskStatus, AuditEntryStatus status, string expected) =>
        Assert.That(AuditDisplay.StatusTitle(Entry() with { TaskStatus = taskStatus }, status), Is.EqualTo(expected));

    /// <summary>Clean shutdown cut before the VM was off: said in words; the same Proxmox text on another action stays as it is.</summary>
    [TestCase(AuditActions.Shutdown, "arrêt propre interrompu, la VM ne s'était pas encore éteinte")]
    [TestCase(AuditActions.Backup, "received interrupt")]
    public void TaskError_WhenTheTaskReceivedAnInterrupt_ShouldSayItInWordsForAShutdown(string action, string said)
    {
        var entry = Entry() with { Action = action, Success = false, Upid = PveUpid, TaskStatus = "received interrupt" };

        Assert.Multiple(() =>
        {
            Assert.That(AuditDisplay.TaskError(entry), Is.EqualTo(said));
            Assert.That(AuditDisplay.StatusTitle(entry, AuditDisplay.Status(entry)), Is.EqualTo($"Erreur : {said}"));
        });
    }

    private static AuditEntryDto Entry() => new()
    {
        Id = 1,
        Timestamp = DateTimeOffset.UtcNow,
        UserId = "user:marc",
        UserEmail = "marc@example.com",
        Action = AuditActions.Reboot,
        EntityType = AuditEntityTypes.VirtualMachine,
        EntityId = "108",
        EntityName = "web-front-01",
        DatacenterId = "dc-paris",
        DatacenterName = "Paris DC1",
        Success = true,
        DurationMs = 65_012
    };
}
