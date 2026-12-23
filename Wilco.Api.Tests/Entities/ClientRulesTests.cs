using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);

    private static ClientDto Client(string code = "acme", string name = "ACME Industrie", string dc = "metz", string? pool = null) =>
        new() { Code = code, Name = name, DatacenterId = dc, Pool = pool ?? code };

    private static GuestSummary Guest(int vmId, string? pool, string status = "running", bool template = false, params string[] tags) => new()
    {
        DatacenterId = "metz", DatacenterName = "Metz", VmId = vmId, Name = $"vm-{vmId}", Status = status, Pool = pool, IsTemplate = template, Tags = tags
    };

    private static IReadOnlyList<AccessGrant> Grants(params AssignmentDto[] assignments) => AccessRules.Grants(assignments);

    private static AssignmentDto Assign(string profile, ScopeType scope = ScopeType.All, string? id = null) =>
        new() { PrincipalId = "p", Profile = profile, ScopeType = scope, ScopeId = id };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Alerts_WhenVmsAndMonitorsHaveIssues_ShouldListThemLikeTheHealthPage", Alerts_WhenVmsAndMonitorsHaveIssues_ShouldListThemLikeTheHealthPage),
            ("ImportPreview_WhenPoolsAreRead_ShouldSortNewKnownEmptyExcludedAndInvalid", ImportPreview_WhenPoolsAreRead_ShouldSortNewKnownEmptyExcludedAndInvalid),
            ("Upsert_WhenFieldsAreWrong_ShouldExplainTheFirstOne", Upsert_WhenFieldsAreWrong_ShouldExplainTheFirstOne),
            ("LastUpdate_WhenTasksOfSeveralClientsAreRead_ShouldTakeTheLatestSuccessfulUpdateOfTheClient", LastUpdate_WhenTasksOfSeveralClientsAreRead_ShouldTakeTheLatestSuccessfulUpdateOfTheClient),
            ("SinceCreation_WhenAVmIdWasReused_ShouldKeepOnlyTheLinesOfTheCurrentVm", SinceCreation_WhenAVmIdWasReused_ShouldKeepOnlyTheLinesOfTheCurrentVm),
            ("Search_WhenTextAndAlertsFilterAreGiven_ShouldMatchWithoutCaseNorAccents", Search_WhenTextAndAlertsFilterAreGiven_ShouldMatchWithoutCaseNorAccents),
            ("ImportPreview_WhenSemaphoreHasAnEnvironmentOfTheSameName_ShouldMatchItAndItsVersion", ImportPreview_WhenSemaphoreHasAnEnvironmentOfTheSameName_ShouldMatchItAndItsVersion),
            ("GuacamoleConnections_WhenGroupIsSetOrNot_ShouldKeepTheClientConnections", GuacamoleConnections_WhenGroupIsSetOrNot_ShouldKeepTheClientConnections),
            ("ImportPreview_WhenEnvironmentIsNamedOtherwiseButCarriesTheClientCode_ShouldMatchItByClientCode", ImportPreview_WhenEnvironmentIsNamedOtherwiseButCarriesTheClientCode_ShouldMatchItByClientCode),
            ("Monitors_WhenNoFilterIsSet_ShouldTakeTheGroupNamedLikeTheClientOrTheCodePrefix", Monitors_WhenNoFilterIsSet_ShouldTakeTheGroupNamedLikeTheClientOrTheCodePrefix),
            ("Search_WhenChannelNameIsTyped_ShouldFindTheClientsOfTheChannel", Search_WhenChannelNameIsTyped_ShouldFindTheClientsOfTheChannel),
            ("View_WhenSupportIsGivenAcme_ShouldSeeAcmeOnly", View_WhenSupportIsGivenAcme_ShouldSeeAcmeOnly),
            ("ViewWhenUnreadable_WhenScopeCoversTheClientOrOnlyAVm_ShouldShowItOrSayItCannotBeConfirmed", ViewWhenUnreadable_WhenScopeCoversTheClientOrOnlyAVm_ShouldShowItOrSayItCannotBeConfirmed),
            ("Variable_WhenJsonIsGiven_ShouldReadTheTopLevelValue", Variable_WhenJsonIsGiven_ShouldReadTheTopLevelValue),
            ("Code_WhenValueIsGiven_ShouldAcceptLowercaseCodesOnly", Code_WhenValueIsGiven_ShouldAcceptLowercaseCodesOnly),
            ("IsClientDatacenter_WhenSettingListsNames_ShouldMatchWithoutCase", IsClientDatacenter_WhenSettingListsNames_ShouldMatchWithoutCase),
            ("View_WhenOnlyOneVmIsGiven_ShouldBePartialWithThatVm", View_WhenOnlyOneVmIsGiven_ShouldBePartialWithThatVm),
            ("ReproduceLink_WhenVersionIsKnownOrNot_ShouldPrefillTheLaboNote", ReproduceLink_WhenVersionIsKnownOrNot_ShouldPrefillTheLaboNote),
            ("DuplicatesRun_WhenTheAuditLineRepeatsALaunchedTask_ShouldBeDropped", DuplicatesRun_WhenTheAuditLineRepeatsALaunchedTask_ShouldBeDropped),
            ("Vm_WhenRunning_ShouldOfferRebootAndShutdownAndReadItsRole", Vm_WhenRunning_ShouldOfferRebootAndShutdownAndReadItsRole),
            ("Monitors_WhenAnotherClientCodeStartsWithThisOne_ShouldLeaveItsProbesToIt", Monitors_WhenAnotherClientCodeStartsWithThisOne_ShouldLeaveItsProbesToIt),
            ("GuacamoleConnections_WhenAnotherClientCodeStartsWithThisOne_ShouldLeaveItsConnectionsToIt", GuacamoleConnections_WhenAnotherClientCodeStartsWithThisOne_ShouldLeaveItsConnectionsToIt),
            ("Uptime_WhenMonitorsDiffer_ShouldReportTheWorst", Uptime_WhenMonitorsDiffer_ShouldReportTheWorst),
            ("Merge_WhenTheSameTaskIsInSeveralSources_ShouldKeepTheFirstOnce", Merge_WhenTheSameTaskIsInSeveralSources_ShouldKeepTheFirstOnce),
            ("AuditVmId_WhenEntryIsAVmOrARefusal_ShouldGiveTheVm", AuditVmId_WhenEntryIsAVmOrARefusal_ShouldGiveTheVm),
            ("View_WhenGivenTheDatacenter_ShouldSeeEveryClientOfItOnly", View_WhenGivenTheDatacenter_ShouldSeeEveryClientOfItOnly),
            ("PoolMissing_ShouldAlertOnlyWhenThePoolsWereReadAndItIsNotThere", PoolMissing_ShouldAlertOnlyWhenThePoolsWereReadAndItIsNotThere),
            ("""Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported ("wilco")""", () => Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported("wilco")),
            ("""Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported ("registre")""", () => Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported("registre")),
            ("""Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported ("catalogue")""", () => Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported("catalogue")),
            ("""Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported ("nouveau")""", () => Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported("nouveau")),
            ("ConnectionsOfVms_WhenOnlySomeVmsAreGiven_ShouldKeepTheirConnections", ConnectionsOfVms_WhenOnlySomeVmsAreGiven_ShouldKeepTheirConnections),
            ("ImportPreview_WhenTheEnvironmentIsAlreadyAttachedToAnotherRecord_ShouldImportThePoolWithoutIt", ImportPreview_WhenTheEnvironmentIsAlreadyAttachedToAnotherRecord_ShouldImportThePoolWithoutIt),
            ("MonitorsOfVms_WhenOnlySomeVmsAreSeen_ShouldKeepTheirMonitorsOnly", MonitorsOfVms_WhenOnlySomeVmsAreSeen_ShouldKeepTheirMonitorsOnly),
            ("Alerts_WhenAProbeIsDown_ShouldGiveItsServiceFamily", Alerts_WhenAProbeIsDown_ShouldGiveItsServiceFamily),
            ("HistoryAudit_WhenOnlyOneVmIsSeen_ShouldHideWhatConcernsTheOtherVms", HistoryAudit_WhenOnlyOneVmIsSeen_ShouldHideWhatConcernsTheOtherVms),
            ("ImportPreview_WhenSamePoolIsKnownOnTheDatacenterUnderAnotherCode_ShouldBeKnown", ImportPreview_WhenSamePoolIsKnownOnTheDatacenterUnderAnotherCode_ShouldBeKnown),
            ("ImportPreview_WhenNameIsNotAValidCode_ShouldBeInvalid", ImportPreview_WhenNameIsNotAValidCode_ShouldBeInvalid),
            ("ImportPreview_WhenThePoolListIsEmptyButVmsCarryTheirPool_ShouldStillListThesePools", ImportPreview_WhenThePoolListIsEmptyButVmsCarryTheirPool_ShouldStillListThesePools),
            ("View_WhenOnlyTheInfrastructureIsGiven_ShouldSeeNoClient", View_WhenOnlyTheInfrastructureIsGiven_ShouldSeeNoClient),
            ("Alerts_WhenBackupIsExactlyAtTheThreshold_ShouldNotAlert", Alerts_WhenBackupIsExactlyAtTheThreshold_ShouldNotAlert),
            ("HistoryAudit_WhenTheWholeClientIsSeen_ShouldKeepItsLinesItsVmsAndItsRefusals", HistoryAudit_WhenTheWholeClientIsSeen_ShouldKeepItsLinesItsVmsAndItsRefusals),
            ("PoolGuests_WhenDatacenterHasOtherPoolsAndTemplates_ShouldKeepTheClientVmsOnly", PoolGuests_WhenDatacenterHasOtherPoolsAndTemplates_ShouldKeepTheClientVmsOnly),
            ("""ImportPreview_WhenPoolIsRead_ShouldGiveTheReasonInClearText ("client.point", "code invalide")""", () => ImportPreview_WhenPoolIsRead_ShouldGiveTheReasonInClearText("client.point", "code invalide")),
            ("""ImportPreview_WhenPoolIsRead_ShouldGiveTheReasonInClearText ("registre", "code réservé")""", () => ImportPreview_WhenPoolIsRead_ShouldGiveTheReasonInClearText("registre", "code réservé")),
            ("""ImportPreview_WhenPoolIsRead_ShouldGiveTheReasonInClearText ("acme", "nouveau")""", () => ImportPreview_WhenPoolIsRead_ShouldGiveTheReasonInClearText("acme", "nouveau")),
            ("""NameOf_WhenCommentIsGiven_ShouldTakeItsFirstLine (null, "acme", "acme")""", () => NameOf_WhenCommentIsGiven_ShouldTakeItsFirstLine(null, "acme", "acme")),
            ("""NameOf_WhenCommentIsGiven_ShouldTakeItsFirstLine ("  ACME Industrie  \nseconde ligne", "acme", "ACME Industrie")""", () => NameOf_WhenCommentIsGiven_ShouldTakeItsFirstLine("  ACME Industrie  \nseconde ligne", "acme", "ACME Industrie")),
            ("""NameOf_WhenCommentIsGiven_ShouldTakeItsFirstLine ("A", "acme", "acme")""", () => NameOf_WhenCommentIsGiven_ShouldTakeItsFirstLine("A", "acme", "acme")),
            ("""ActionTitle_WhenActionIsKnownOrNot_ShouldGiveItsFrenchLabel (AuditActions.Reboot, "Redémarrer")""", () => ActionTitle_WhenActionIsKnownOrNot_ShouldGiveItsFrenchLabel(AuditActions.Reboot, "Redémarrer")),
            ("""ActionTitle_WhenActionIsKnownOrNot_ShouldGiveItsFrenchLabel (AuditActions.ClientImport, "Fiche importée")""", () => ActionTitle_WhenActionIsKnownOrNot_ShouldGiveItsFrenchLabel(AuditActions.ClientImport, "Fiche importée")),
            ("""ActionTitle_WhenActionIsKnownOrNot_ShouldGiveItsFrenchLabel ("ActionInconnue", "ActionInconnue")""", () => ActionTitle_WhenActionIsKnownOrNot_ShouldGiveItsFrenchLabel("ActionInconnue", "ActionInconnue")),
            ("""ActionTitle_WhenAClientRunIsRefused_ShouldNotSayLaunched (true, "Opération lancée")""", () => ActionTitle_WhenAClientRunIsRefused_ShouldNotSayLaunched(true, "Opération lancée")),
            ("""ActionTitle_WhenAClientRunIsRefused_ShouldNotSayLaunched (false, "Opération refusée")""", () => ActionTitle_WhenAClientRunIsRefused_ShouldNotSayLaunched(false, "Opération refusée")),
            ("ClientDatacenters_WhenSettingHasBlanksAndDuplicates_ShouldListEachNameOnce", ClientDatacenters_WhenSettingHasBlanksAndDuplicates_ShouldListEachNameOnce),
            ("""IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded ("labo", null, true)""", () => IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded("labo", null, true)),
            ("""IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded ("LABO", null, true)""", () => IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded("LABO", null, true)),
            ("""IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded ("labo-metz", "labo-metz", true)""", () => IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded("labo-metz", "labo-metz", true)),
            ("""IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded ("acme", "labo-metz", false)""", () => IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded("acme", "labo-metz", false)));

        void Alerts_WhenVmsAndMonitorsHaveIssues_ShouldListThemLikeTheHealthPage()
        {
            ClientVmDto[] vms =
            [
                ClientRules.Vm(Guest(5000, "acme"), new ClientBackupDto { At = _Now.AddDays(-1), Storage = "pbs" }, false),
                ClientRules.Vm(Guest(5001, "acme"), new ClientBackupDto { At = _Now.AddDays(-9), Storage = "pbs" }, false),
                ClientRules.Vm(Guest(5002, "acme"), null, false),
                ClientRules.Vm(Guest(5003, "acme", tags: [BackupPolicy.ExcludeTag]), null, false),
                ClientRules.Vm(Guest(5004, "acme", "stopped"), null, false),
                ClientRules.Vm(Guest(5005, "acme", "stopped"), null, false)
            ];
            UptimeMonitorDto[] monitors =
            [
                new() { Name = "acme · app", Status = UptimeStatus.Down, Message = "timeout" },
                new() { Name = "acme · MariaDB", Status = UptimeStatus.Maintenance }
            ];

            var alerts = ClientRules.Alerts(vms, monitors, _Now, 7, new Dictionary<int, string?> { [5005] = "stopped" });

            Assert.Multiple(() =>
            {
                Assert.That(alerts.Select(a => (a.Kind, a.VmId)), Is.EqualTo(new (ClientAlertKind, int?)[]
                {
                    (ClientAlertKind.BackupOld, 5001), (ClientAlertKind.BackupMissing, 5002), (ClientAlertKind.VmStopped, 5004), (ClientAlertKind.MonitorDown, null)
                }), "tag « nobackup » et arrêt demandé à la HA : pas d'alerte ; maintenance : pas d'alerte");
                Assert.That(alerts[0].Message, Does.Contain("9 j").And.Contain("7 j"));
                Assert.That(alerts.Select(a => a.AgeDays), Is.EqualTo(new int?[] { 9, null, null, null }), "âge : sauvegarde ancienne seulement");
                Assert.That(alerts[^1] is { Subject: "acme · app" } && alerts[^1].Message.Contains("timeout", StringComparison.Ordinal), Is.True);
            });
        }

        // ------------------------------------------------------------------------------------------- Import
        void ImportPreview_WhenPoolsAreRead_ShouldSortNewKnownEmptyExcludedAndInvalid()
        {
            var pools = new (string, string?)[]
            {
                ("acme", "ACME Industrie"), ("boreal", "Boréal Distribution"), ("labo", "Labo"), ("vide", null), ("Mixte", "Majuscules"), ("tiers", "Tiers")
            };
            var guests = new[]
            {
                Guest(5000, "acme"), Guest(5001, "acme"), Guest(5010, "boreal"), Guest(9000, "labo"), Guest(5100, "Mixte"), Guest(1300, "tiers"),
                Guest(9001, "vide", template: true)
            };
            var known = new[] { Client("boreal", "Boréal") };

            var items = ClientRules.ImportPreview("metz", pools, guests, known, [], excluded: ["tiers"]).ToDictionary(i => i.Pool);

            Assert.Multiple(() =>
            {
                Assert.That(items["acme"] is { Status: ClientImportStatus.New, Code: "acme", Name: "ACME Industrie", VmCount: 2 }, Is.True);
                Assert.That(items["boreal"].Status, Is.EqualTo(ClientImportStatus.Known));
                Assert.That(items["labo"].Status, Is.EqualTo(ClientImportStatus.Excluded), "le pool « labo » n'est jamais un client");
                Assert.That(items["tiers"].Status, Is.EqualTo(ClientImportStatus.Excluded), "pool réglé du labo");
                Assert.That(items["vide"] is { Status: ClientImportStatus.Empty, VmCount: 0 }, Is.True, "un template ne compte pas");
                Assert.That(items["Mixte"] is { Status: ClientImportStatus.New, Code: "mixte" }, Is.True, "code en minuscules");
                Assert.That(items.Keys, Is.EqualTo(new[] { "acme", "boreal", "labo", "Mixte", "tiers", "vide" }), "par nom de pool");
            });
        }

        void Upsert_WhenFieldsAreWrong_ShouldExplainTheFirstOne()
        {
            var ok = new ClientUpsertRequest { Code = "acme", Name = "ACME Industrie", DatacenterId = "metz", Pool = "acme" };

            Assert.Multiple(() =>
            {
                Assert.That(ClientValidator.Upsert(ok, isCreate: true), Is.Null);
                Assert.That(ClientValidator.Upsert(ok with { Code = "ACME" }, isCreate: true), Is.Not.Null);
                Assert.That(ClientValidator.Upsert(ok with { Code = "ACME" }, isCreate: false), Is.Null, "le code ne change jamais : non revérifié");
                Assert.That(ClientValidator.Upsert(ok with { Name = " ACME" }, isCreate: true), Is.Not.Null);
                Assert.That(ClientValidator.Upsert(ok with { DatacenterId = "" }, isCreate: true), Is.Not.Null);
                Assert.That(ClientValidator.Upsert(ok with { Pool = "a b" }, isCreate: true), Is.Not.Null);
                Assert.That(ClientValidator.Upsert(ok with { Code = "acme-prod", Pool = "acme.prod" }, isCreate: true), Is.Null,
                    "un pool Proxmox peut contenir un point (pve-poolid) : la fiche se crée à la main avec un code valide");
                Assert.That(ClientValidator.Upsert(ok with { Code = "wilco" }, isCreate: true), Does.Contain("réservé"));
                Assert.That(ClientValidator.Upsert(ok with { SemaphoreEnvironmentId = 3 }, isCreate: true), Is.Not.Null, "environnement sans projet");
                Assert.That(ClientValidator.Upsert(ok with { SemaphoreEnvironmentId = 3, SemaphoreProjectId = 1 }, isCreate: true), Is.Null);
                Assert.That(ClientValidator.Upsert(ok with { AppVersion = "2025 3" }, isCreate: true), Is.Not.Null);
                Assert.That(ClientValidator.Upsert(ok with { Notes = new string('x', 2001) }, isCreate: true), Is.Not.Null);
            });
        }

        void LastUpdate_WhenTasksOfSeveralClientsAreRead_ShouldTakeTheLatestSuccessfulUpdateOfTheClient()
        {
            SemaphoreTaskDto[] tasks =
            [
                new() { Id = 1, TemplateName = "Mettre à jour l'application", Status = SemaphoreTaskStatus.Success, End = _Now.AddDays(-5), ExtraVarsJson = "{\"client_code\":\"acme\"}" },
                new() { Id = 2, TemplateName = "Mettre à jour l'application", Status = SemaphoreTaskStatus.Error, End = _Now.AddDays(-1), ExtraVarsJson = "{\"client_code\":\"acme\"}" },
                new() { Id = 3, TemplateName = "mettre à jour l'application", Status = SemaphoreTaskStatus.Success, End = _Now.AddDays(-2), ExtraVarsJson = "{\"client_code\":\"ACME\"}" },
                new() { Id = 4, TemplateName = "Mettre à jour l'application", Status = SemaphoreTaskStatus.Success, End = _Now, ExtraVarsJson = "{\"client_code\":\"boreal\"}" },
                new() { Id = 5, TemplateName = "Redémarrer le service de l'application", Status = SemaphoreTaskStatus.Success, End = _Now, ExtraVarsJson = "{\"pool\":\"acme\"}" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.LastUpdate(tasks, Client(), "Mettre à jour")?.Id, Is.EqualTo(3));
                Assert.That(ClientRules.LastUpdate(tasks, Client(), " "), Is.Null, "préfixe vide : non calculée");
                Assert.That(ClientRules.BelongsTo(tasks[4], Client()), Is.True, "par le pool, à défaut du code");
                Assert.That(ClientRules.BelongsTo(new SemaphoreTaskDto { EnvironmentId = 7 }, Client() with { SemaphoreEnvironmentId = 7 }), Is.True,
                    "lancée avec l'environnement du client");
                Assert.That(ClientRules.BelongsTo(tasks[3], Client()), Is.False);
            });
        }

        // <summary>
        // Proxmox hands free numbers out again, "Supprimer acme-old-01" of an old VM with the same number went into the history of the
        // new one. Only its lines after its creation remain (meta ctime, margin included); unknown date, everything; name changed, nothing lost.
        // </summary>
        void SinceCreation_WhenAVmIdWasReused_ShouldKeepOnlyTheLinesOfTheCurrentVm()
        {
            var created = new DateTimeOffset(2026, 10, 20, 9, 0, 0, TimeSpan.Zero);
            AuditEntryDto At(long id, string type, string entityId, DateTimeOffset at, string? name = null) =>
                Entry(id, type, entityId, "Reboot") with { Timestamp = at, EntityName = name };
            AuditEntryDto[] entries =
            [
                At(1, AuditEntityTypes.VirtualMachine, "5000", created.AddDays(-3), "acme-old-01"),
                At(2, AuditEntityTypes.VirtualMachine, "5000", created.AddMinutes(-2), "acme-app-01"),
                At(3, AuditEntityTypes.VirtualMachine, "5000", created.AddDays(1), "acme-app-01"),
                At(4, AuditEntityTypes.VirtualMachine, "5000", created.AddDays(2), "acme-web-01"),
                At(5, AuditEntityTypes.Container, "5001", created.AddDays(-30)),
                At(6, AuditEntityTypes.VirtualMachine, "5002", created.AddDays(-30)),
                At(7, AuditEntityTypes.Client, "acme", created.AddDays(-30)),
                At(8, AuditEntityTypes.Security, "client:acme/5001", created.AddDays(-30))
            ];

            var kept = ClientRules.SinceCreation(entries, new Dictionary<int, DateTimeOffset> { [5000] = created, [5001] = created });

            Assert.That(kept.Select(e => e.Id), Is.EqualTo(new long[] { 2, 3, 4, 6, 7, 8 }),
                "ancienne VM au même n° retirée (1, 5) ; création à 2 min près, renommage, date inconnue (5002), client et refus gardés");
        }

        void Search_WhenTextAndAlertsFilterAreGiven_ShouldMatchWithoutCaseNorAccents()
        {
            ClientSummaryDto[] clients =
            [
                new() { Code = "boreal", Name = "Boréal Distribution", DatacenterId = "metz", DatacenterName = "Metz" },
                new() { Code = "eole", Name = "Éole Énergie", DatacenterId = "metz", AppVersion = "1.3.0", Alerts = [new() { Kind = ClientAlertKind.VmStopped }] },
                new() { Code = "fjord", Name = "Fjord Logistique", DatacenterId = "metz", Error = "Metz ne répond pas" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.Search(clients, "boreal", false, 14).Select(c => c.Code), Is.EqualTo(new[] { "boreal" }));
                Assert.That(ClientRules.Search(clients, "ENERGIE", false, 14).Select(c => c.Code), Is.EqualTo(new[] { "eole" }));
                Assert.That(ClientRules.Search(clients, "1.3", false, 14).Select(c => c.Code), Is.EqualTo(new[] { "eole" }), "version");
                Assert.That(ClientRules.Search(clients, "metz", false, 14), Has.Count.EqualTo(1), "datacenter (nom connu seulement)");
                Assert.That(ClientRules.Search(clients, null, true, 14).Select(c => c.Code), Is.EqualTo(new[] { "eole", "fjord" }),
                    "alertes seulement : un datacenter illisible compte");
            });
        }

        void ImportPreview_WhenSemaphoreHasAnEnvironmentOfTheSameName_ShouldMatchItAndItsVersion()
        {
            SemaphoreEnvironmentDto[] environments =
            [
                new() { Id = 1, Name = ".regles", ExtraVarsJson = "{\"vmid_base\":5000}" },
                new() { Id = 2, Name = "ACME", ExtraVarsJson = "{\"client_code\":\"acme\",\"app_version\":\"1.3.0\"}" },
                new() { Id = 3, Name = "boreal", ExtraVarsJson = "pas du json" }
            ];

            var items = ClientRules.ImportPreview("metz", [("acme", null), ("boreal", null)], [Guest(5000, "acme"), Guest(5010, "boreal")], [], environments)
                .ToDictionary(i => i.Pool);

            Assert.Multiple(() =>
            {
                Assert.That(items["acme"] is { SemaphoreEnvironmentId: 2, SemaphoreEnvironmentName: "ACME", AppVersion: "1.3.0" }, Is.True,
                    "sans tenir compte de la casse");
                Assert.That(items["acme"].Name, Is.EqualTo("acme"), "sans commentaire, le code");
                Assert.That(items["boreal"] is { SemaphoreEnvironmentId: 3, AppVersion: null }, Is.True, "variables illisibles : pas de version");
            });
        }

        void GuacamoleConnections_WhenGroupIsSetOrNot_ShouldKeepTheClientConnections()
        {
            GuacamoleConnectionDto[] connections =
            [
                new() { Identifier = "1", Name = "acme-app-01 (RDP)", GroupName = "ACME Industrie", ParentIdentifier = "3" },
                new() { Identifier = "2", Name = "serveur sql", GroupName = "ACME Industrie", ParentIdentifier = "3" },
                new() { Identifier = "3", Name = "acme-old", GroupName = "Archives", ParentIdentifier = "9" },
                new() { Identifier = "4", Name = "boreal-app-01 (RDP)", GroupName = "Boréal Distribution", ParentIdentifier = "4" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.GuacamoleConnections(connections, Client()).Select(c => c.Identifier), Is.EquivalentTo(new[] { "1", "2", "3" }));
                Assert.That(ClientRules.GuacamoleConnections(connections, Client() with { GuacamoleGroup = "9" }).Select(c => c.Identifier),
                    Is.EqualTo(new[] { "3" }), "groupe réglé par son identifiant");
                Assert.That(ClientRules.GuacamoleConnections(connections, Client() with { GuacamoleGroup = "archives" }).Select(c => c.Identifier),
                    Is.EqualTo(new[] { "3" }), "ou par son nom");
            });
        }

        void ImportPreview_WhenEnvironmentIsNamedOtherwiseButCarriesTheClientCode_ShouldMatchItByClientCode()
        {
            SemaphoreEnvironmentDto[] environments =
            [
                new() { Id = 4, Name = "ACME Industrie - prod", ExtraVarsJson = "{\"client_code\":\"ACME\",\"app_version\":\"1.3.0\"}" },
                new() { Id = 5, Name = "boreal", ExtraVarsJson = "{}" },
                new() { Id = 6, Name = "Boréal (ancien)", ExtraVarsJson = "{\"client_code\":\"boreal\"}" }
            ];

            var items = ClientRules.ImportPreview("metz", [("acme", null), ("boreal", null)], [Guest(5000, "acme"), Guest(5010, "boreal")], [], environments)
                .ToDictionary(i => i.Pool);

            Assert.Multiple(() =>
            {
                Assert.That(items["acme"] is { SemaphoreEnvironmentId: 4, AppVersion: "1.3.0" }, Is.True, "client_code, sans tenir compte de la casse");
                Assert.That(items["boreal"].SemaphoreEnvironmentId, Is.EqualTo(5), "le nom d'abord");
                Assert.That(ClientRules.MatchEnvironment(environments, "gamma"), Is.Null);
            });
        }

        // ------------------------------------------------------------------------------------------- Connecteurs
        void Monitors_WhenNoFilterIsSet_ShouldTakeTheGroupNamedLikeTheClientOrTheCodePrefix()
        {
            UptimeMonitorDto[] monitors =
            [
                new() { Name = "web", GroupName = "ACME industrie" }, new() { Name = "acme · MariaDB", GroupName = "Autre" }, new() { Name = "acme-db" },
                new() { Name = "acmes · web", GroupName = "Acmes" }, new() { Name = "boreal · web", GroupName = "Boréal Distribution" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.Monitors(monitors, Client()).Select(m => m.Name), Is.EqualTo(new[] { "web", "acme · MariaDB", "acme-db" }));
                Assert.That(ClientRules.Monitors(monitors, Client() with { UptimeFilter = "Acmes" }).Select(m => m.Name), Is.EqualTo(new[] { "acmes · web" }),
                    "filtre réglé : groupe exact");
                Assert.That(ClientRules.Monitors(monitors, Client() with { UptimeFilter = "acme-" }).Select(m => m.Name), Is.EqualTo(new[] { "acme-db" }),
                    "filtre réglé : début du nom");
            });
        }

        void Search_WhenChannelNameIsTyped_ShouldFindTheClientsOfTheChannel()
        {
            ClientSummaryDto[] clients =
            [
                new() { Code = "citadel", Name = "Citadelle", DatacenterId = "metz", AppVersion = "2.2.0" },
                new() { Code = "delta", Name = "Delta Santé", DatacenterId = "metz", AppVersion = "3.0.1" },
                new() { Code = "boreal", Name = "Boréal", DatacenterId = "metz", AppVersion = "1.1.4" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.Search(clients, "bêta", false, 14, AppChannelsTests.Standard).Select(c => c.Code), Is.EqualTo(new[] { "citadel" }));
                Assert.That(ClientRules.Search(clients, "STABLE", false, 14, AppChannelsTests.Standard).Select(c => c.Code), Is.EqualTo(new[] { "boreal" }));
                Assert.That(ClientRules.Search(clients, "beta", false, 14), Is.Empty, "sans canaux donnés : la recherche d'avant");
            });
        }

        // ------------------------------------------------------------------------------------------- Scope
        void View_WhenSupportIsGivenAcme_ShouldSeeAcmeOnly()
        {
            var grants = Grants(Assign(Profiles.SupportClient, ScopeType.Client, "acme"));

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.MaySee(grants, Client()), Is.True);
                Assert.That(ClientRules.MaySee(grants, Client("boreal")), Is.False);
                Assert.That(ClientRules.View(grants, Client(), [5000, 5001]) is { Visible: true, Partial: false, VmIds.Count: 2 }, Is.True);
                Assert.That(ClientRules.View(grants, Client("boreal"), [5010]).Visible, Is.False);
                Assert.That(ClientRules.AllowsVm(grants, Capabilities.ClientsOperate, Client(), 5000), Is.True);
                Assert.That(ClientRules.AllowsVm(grants, Capabilities.ClientsOperate, Client("boreal"), 5010), Is.False, "VMID d'un autre client");
                Assert.That(ClientRules.CoversClient(grants, Capabilities.ClientsDestroy, Client()), Is.False, "pas de destruction pour le support");
            });
        }

        // ------------------------------------------------------------------------------------------- Datacenter injoignable
        void ViewWhenUnreadable_WhenScopeCoversTheClientOrOnlyAVm_ShouldShowItOrSayItCannotBeConfirmed()
        {
            var client = Grants(Assign(Profiles.SupportClient, ScopeType.Client, "acme"));
            var vm = Grants(Assign(Profiles.SupportClient, ScopeType.Vm, "metz/5001"));
            var other = Grants(Assign(Profiles.SupportClient, ScopeType.Vm, "paris/101"));

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.ViewWhenUnreadable(client, Client()) is { Visible: true, Partial: false, IsUnconfirmed: false, VmIds.Count: 0 }, Is.True,
                    "client entier : montré, VM inconnues");
                Assert.That(ClientRules.ViewWhenUnreadable(vm, Client()) is { Visible: false, IsUnconfirmed: true }, Is.True,
                    "par une VM : ni montré (tous les clients du datacenter le seraient) ni « introuvable »");
                Assert.That(ClientRules.ViewWhenUnreadable(other, Client()), Is.EqualTo(ClientView.None), "aucune VM de ce datacenter");
            });
        }

        void Variable_WhenJsonIsGiven_ShouldReadTheTopLevelValue()
        {
            var fautes = new List<string>();
            foreach (var (json, expected) in Variable_WhenJsonIsGiven_ShouldReadTheTopLevelValueCases)
            {
                try { Check(json, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({json}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string json, string? expected)
            {
                Assert.That(ClientRules.VersionOf(json), Is.EqualTo(expected));
            }
        }

        void Code_WhenValueIsGiven_ShouldAcceptLowercaseCodesOnly()
        {
            var fautes = new List<string>();
            foreach (var (code, valid) in Code_WhenValueIsGiven_ShouldAcceptLowercaseCodesOnlyCases)
            {
                try { Check(code, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({code}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string code, bool valid)
            {
                Assert.That(ClientValidator.IsCode(code), Is.EqualTo(valid));
            }
        }

        void IsClientDatacenter_WhenSettingListsNames_ShouldMatchWithoutCase()
        {
            var fautes = new List<string>();
            foreach (var (setting, name, expected) in IsClientDatacenter_WhenSettingListsNames_ShouldMatchWithoutCaseCases)
            {
                try { Check(setting, name, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({setting}, {name}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string setting, string name, bool expected)
            {
                Assert.That(ClientRules.IsClientDatacenter(setting, name), Is.EqualTo(expected));
            }
        }

        void View_WhenOnlyOneVmIsGiven_ShouldBePartialWithThatVm()
        {
            var grants = Grants(Assign(Profiles.SupportClient, ScopeType.Vm, "metz/5001"));

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.MaySee(grants, Client()), Is.True, "une VM du datacenter : à confirmer avec les VM du pool");
                Assert.That(ClientRules.View(grants, Client(), [5000, 5001]) is { Visible: true, Partial: true } view && view.VmIds.SetEquals([5001]), Is.True);
                Assert.That(ClientRules.View(grants, Client("boreal"), [5010]).Visible, Is.False, "la VM n'est pas dans ce pool");
                Assert.That(ClientRules.AllowsVm(grants, Capabilities.ClientsOperate, Client(), 5001), Is.True);
                Assert.That(ClientRules.AllowsVm(grants, Capabilities.ClientsOperate, Client(), 5000), Is.False);
                Assert.That(ClientRules.MaySee(grants, Client("zeta", dc: "paris")), Is.False);
            });
        }

        void ReproduceLink_WhenVersionIsKnownOrNot_ShouldPrefillTheLaboNote()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.ReproduceNote(Client() with { AppVersion = "1.3.0" }), Is.EqualTo("Reproduction pour ACME Industrie (version 1.3.0)"));
                Assert.That(ClientRules.ReproduceNote(Client()), Is.EqualTo("Reproduction pour ACME Industrie"));
                Assert.That(ClientRules.ReproduceLink(Client()), Is.EqualTo("/lab/new?note=Reproduction%20pour%20ACME%20Industrie"));
                Assert.That(ClientRules.ReproduceLink(Client() with { AppVersion = "2.2.0" }),
                    Is.EqualTo("/lab/new?note=Reproduction%20pour%20ACME%20Industrie%20%28version%202.2.0%29&version=2.2.0"));
                Assert.That(AppLinks.LaboNew(), Is.EqualTo("/lab/new"));
                Assert.That(AppLinks.Client("acme", "history"), Is.EqualTo("/clients/acme?tab=history"));
            });
        }

        void DuplicatesRun_WhenTheAuditLineRepeatsALaunchedTask_ShouldBeDropped()
        {
            var refused = Entry(3, AuditEntityTypes.Client, "acme", AuditActions.ClientRun) with { Success = false };

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.DuplicatesRun(Entry(1, AuditEntityTypes.Client, "acme", AuditActions.ClientRun)), Is.True, "lancement : la tâche a sa ligne");
                Assert.That(ClientRules.DuplicatesRun(Entry(2, AuditEntityTypes.Client, "acme", AuditActions.ClientRunEnd)), Is.True, "fin : idem");
                Assert.That(ClientRules.DuplicatesRun(refused), Is.False, "un refus, sans tâche, reste");
                Assert.That(ClientRules.DuplicatesRun(Entry(4, AuditEntityTypes.Client, "acme", AuditActions.ClientImport)), Is.False);
                Assert.That(ClientRules.DuplicatesRun(Entry(5, AuditEntityTypes.VirtualMachine, "5000", AuditActions.ClientRunEnd)), Is.False);
            });
        }

        // ------------------------------------------------------------------------------------------- VMs and alerts
        void Vm_WhenRunning_ShouldOfferRebootAndShutdownAndReadItsRole()
        {
            var vm = ClientRules.Vm(Guest(5000, "acme", tags: ["client", "acme", "app"]), null, canOperate: true);
            var stopped = ClientRules.Vm(Guest(5002, "acme", "stopped", tags: ["MariaDB"]), null, canOperate: false);

            Assert.Multiple(() =>
            {
                Assert.That(vm is { Role: "Application", BackupExpected: true, CanOperate: true }, Is.True);
                Assert.That(vm.AllowedActions, Is.EquivalentTo(new[] { PowerAction.Reboot, PowerAction.Shutdown }), "ni arrêt forcé ni reset");
                Assert.That(stopped is { Role: "MariaDB", BackupExpected: false }, Is.True);
                Assert.That(stopped.AllowedActions, Is.EqualTo(new[] { PowerAction.Start }));
            });
        }

        void Monitors_WhenAnotherClientCodeStartsWithThisOne_ShouldLeaveItsProbesToIt()
        {
            UptimeMonitorDto[] monitors = [new() { Name = "acme-db" }, new() { Name = "acme-lyon" }, new() { Name = "acme-lyon · web" }];
            string[] codes = ["acme", "acme-lyon"];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.Monitors(monitors, Client(), codes: codes).Select(m => m.Name), Is.EqualTo(new[] { "acme-db" }),
                    "les sondes d'« acme-lyon » ne sont pas à « acme »");
                Assert.That(ClientRules.Monitors(monitors, Client() with { Code = "acme-lyon" }, codes: codes).Select(m => m.Name),
                    Is.EqualTo(new[] { "acme-lyon", "acme-lyon · web" }));
            });
        }

        void GuacamoleConnections_WhenAnotherClientCodeStartsWithThisOne_ShouldLeaveItsConnectionsToIt()
        {
            GuacamoleConnectionDto[] connections = [new() { Name = "acme-app-01 (RDP)" }, new() { Name = "acme-lyon-app-01 (RDP)" }];
            string[] codes = ["acme", "acme-lyon"];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.GuacamoleConnections(connections, Client(), codes).Select(c => c.Name), Is.EqualTo(new[] { "acme-app-01 (RDP)" }));
                Assert.That(ClientRules.GuacamoleConnections(connections, Client() with { Code = "acme-lyon" }, codes).Select(c => c.Name),
                    Is.EqualTo(new[] { "acme-lyon-app-01 (RDP)" }));
            });
        }

        void Uptime_WhenMonitorsDiffer_ShouldReportTheWorst()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.Uptime([]), Is.Null);
                Assert.That(ClientRules.Uptime([new() { Status = UptimeStatus.Up }, new() { Status = UptimeStatus.Maintenance }]),
                    Is.EqualTo(new ClientUptimeDto { Status = UptimeStatus.Maintenance, Up = 1, Total = 2 }));
                Assert.That(ClientRules.Uptime([new() { Status = UptimeStatus.Pending }, new() { Status = UptimeStatus.Down }])!.Status,
                    Is.EqualTo(UptimeStatus.Down));
            });
        }

        // ------------------------------------------------------------------------------------------- Historique, tableau de bord, labo
        void Merge_WhenTheSameTaskIsInSeveralSources_ShouldKeepTheFirstOnce()
        {
            ClientHistoryEntryDto Entry(ClientHistorySource source, int hours, string? upid, string title) =>
                new() { Source = source, At = _Now.AddHours(-hours), Upid = upid, Title = title };

            var merged = ClientRules.Merge(3,
                [Entry(ClientHistorySource.Audit, 1, "UPID:a", "Opération depuis la fiche")],
                [Entry(ClientHistorySource.Audit, 1, "UPID:a", "Redémarrer"), Entry(ClientHistorySource.Audit, 5, null, "Fiche modifiée")],
                [Entry(ClientHistorySource.Proxmox, 1, "UPID:a", "qmreboot"), Entry(ClientHistorySource.Proxmox, 3, "UPID:b", "vzdump")],
                [Entry(ClientHistorySource.Semaphore, 2, null, "Mettre à jour l'application"), Entry(ClientHistorySource.Semaphore, 9, null, "trop ancien")]);

            Assert.That(merged.Select(e => e.Title), Is.EqualTo(new[] { "Opération depuis la fiche", "Mettre à jour l'application", "vzdump" }));
        }

        void AuditVmId_WhenEntryIsAVmOrARefusal_ShouldGiveTheVm()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.AuditVmId(_History[2]), Is.EqualTo(5000));
                Assert.That(ClientRules.AuditVmId(_History[6]), Is.EqualTo(5010));
                Assert.That(ClientRules.AuditVmId(_History[8]), Is.Null, "refus sur le client");
                Assert.That(ClientRules.AuditVmId(_History[0]), Is.Null);
            });
        }

        void View_WhenGivenTheDatacenter_ShouldSeeEveryClientOfItOnly()
        {
            var grants = Grants(Assign(Profiles.OperateurClient, ScopeType.Datacenter, "metz"));

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.MaySee(grants, Client("boreal")), Is.True);
                Assert.That(ClientRules.MaySee(grants, Client("zeta", dc: "paris")), Is.False);
                Assert.That(ClientRules.CoversClient(grants, Capabilities.ClientsDestroy, Client()), Is.True);
            });
        }

        void PoolMissing_ShouldAlertOnlyWhenThePoolsWereReadAndItIsNotThere()
        {
            var client = new ClientDto { Code = "vide", Name = "Client Vide", DatacenterId = "dc", Pool = "vide" };

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.PoolMissing(client, ["acme"], "Metz")?.Kind, Is.EqualTo(ClientAlertKind.PoolMissing));
                Assert.That(ClientRules.PoolMissing(client, ["acme", "VIDE"], "Metz"), Is.Null, "présent, sans tenir compte de la casse");
                Assert.That(ClientRules.PoolMissing(client, null, "Metz"), Is.Null, "pools illisibles : rien n'est dit");
            });
        }

        void Code_WhenItIsALiteralSegmentOfTheClientsPages_ShouldBeReservedAndNotImported(string code)
        {
            var items = ClientRules.ImportPreview("metz", [(code, "Pool au nom réservé")], [Guest(5000, code)], [], []);

            Assert.Multiple(() =>
            {
                Assert.That(ClientValidator.IsCode(code), Is.False, "/clients/" + code + " masquerait la fiche");
                Assert.That(items.Single().Status, Is.EqualTo(ClientImportStatus.Invalid), "nom à reprendre");
            });
        }

        void ConnectionsOfVms_WhenOnlySomeVmsAreGiven_ShouldKeepTheirConnections()
        {
            GuacamoleConnectionDto[] connections =
            [
                new() { Identifier = "1", Name = "acme-app-01 (RDP)" }, new() { Identifier = "2", Name = "acme-db-01 (SSH)" },
                new() { Identifier = "3", Name = "acme-db-010 (SSH)" }
            ];

            Assert.That(ClientRules.ConnectionsOfVms(connections, ["ACME-DB-01", ""]).Select(c => c.Identifier), Is.EqualTo(new[] { "2" }));
        }

        void ImportPreview_WhenTheEnvironmentIsAlreadyAttachedToAnotherRecord_ShouldImportThePoolWithoutIt()
        {
            SemaphoreEnvironmentDto[] environments = [new() { Id = 7, Name = "acme", ExtraVarsJson = "{\"client_code\":\"acme-ind\"}" }];
            var known = new[] { Client("acme-ind", pool: "acme-ind") with { SemaphoreEnvironmentId = 7 } };

            var item = ClientRules.ImportPreview("metz", [("acme", null)], [Guest(5000, "acme")], known, environments).Single();

            Assert.That(item is { Status: ClientImportStatus.New, SemaphoreEnvironmentId: null, AppVersion: null }, Is.True,
                "deux fiches n'écrivent jamais dans le même environnement");
        }

        // ------------------------------------------------------------------------------------------- Partial view: probes and history
        void MonitorsOfVms_WhenOnlySomeVmsAreSeen_ShouldKeepTheirMonitorsOnly()
        {
            UptimeMonitorDto[] monitors =
            [
                new() { Id = 1, Name = "acme · app" }, new() { Id = 2, Name = "acme-db-01 · MariaDB" }, new() { Id = 3, Name = "acme-db-010" }
            ];

            Assert.That(ClientRules.MonitorsOfVms(monitors, ["acme-db-01"]).Select(m => m.Id), Is.EqualTo(new[] { 2 }));
        }

        void Alerts_WhenAProbeIsDown_ShouldGiveItsServiceFamily()
        {
            UptimeMonitorDto[] monitors = [new() { Id = 1, Name = "citadel · app", Status = UptimeStatus.Down }];

            var alert = ClientRules.Alerts([], monitors, DateTimeOffset.UtcNow, 7, families: "Base=mariadb;Web=app").Single();

            Assert.That(alert is { Kind: ClientAlertKind.MonitorDown, Family: "Web" }, Is.True, $"famille : {alert.Family}");
        }

        void HistoryAudit_WhenOnlyOneVmIsSeen_ShouldHideWhatConcernsTheOtherVms()
        {
            var kept = ClientRules.HistoryAudit(_History, Client(), new ClientView(true, true, new HashSet<int> { 5001 }));

            Assert.That(kept.Select(e => e.Id), Is.EqualTo(new long[] { 1, 4, 5, 8 }),
                "fiche, opération sur la VM vue (même UPID), sa ligne, le refus qui la vise ; ni l'opération sur 5000, ni celle sans tâche, ni les autres refus");
        }

        void ImportPreview_WhenSamePoolIsKnownOnTheDatacenterUnderAnotherCode_ShouldBeKnown()
        {
            var items = ClientRules.ImportPreview("metz", [("acme", null)], [Guest(5000, "acme")], [Client("acme-sa", pool: "acme")], []);

            Assert.That(items.Single().Status, Is.EqualTo(ClientImportStatus.Known));
        }

        void ImportPreview_WhenNameIsNotAValidCode_ShouldBeInvalid()
        {
            var items = ClientRules.ImportPreview("metz", [("client.point", "Point")], [Guest(5000, "client.point")], [], []);

            Assert.That(items.Single().Status, Is.EqualTo(ClientImportStatus.Invalid));
        }

        void ImportPreview_WhenThePoolListIsEmptyButVmsCarryTheirPool_ShouldStillListThesePools()
        {
            var items = ClientRules.ImportPreview("metz", [], [Guest(5000, "acme"), Guest(5001, "acme")], [], []);

            Assert.That(items.Single() is { Pool: "acme", Name: "acme", VmCount: 2, Status: ClientImportStatus.New, DatacenterId: "metz" }, Is.True);
        }

        void View_WhenOnlyTheInfrastructureIsGiven_ShouldSeeNoClient()
        {
            var grants = Grants(Assign(Profiles.OperateurInfra));

            Assert.That(ClientRules.MaySee(grants, Client()), Is.False);
        }

        void Alerts_WhenBackupIsExactlyAtTheThreshold_ShouldNotAlert()
        {
            var vm = ClientRules.Vm(Guest(5000, "acme"), new ClientBackupDto { At = _Now.AddDays(-7), Storage = "pbs" }, false);

            Assert.That(ClientRules.Alerts([vm], [], _Now, 7), Is.Empty);
        }

        void HistoryAudit_WhenTheWholeClientIsSeen_ShouldKeepItsLinesItsVmsAndItsRefusals()
        {
            var kept = ClientRules.HistoryAudit(_History, Client(), new ClientView(true, false, new HashSet<int> { 5000, 5001, 5002 }));

            Assert.That(kept.Select(e => e.Id), Is.EqualTo(new long[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }), "ni un autre client, ni un code qui commence pareil");
        }

        void PoolGuests_WhenDatacenterHasOtherPoolsAndTemplates_ShouldKeepTheClientVmsOnly() =>
            Assert.That(ClientRules.PoolGuests([Guest(5001, "acme"), Guest(5000, "acme"), Guest(5010, "boreal"), Guest(9000, "acme", template: true)], Client())
                .Select(g => g.VmId), Is.EqualTo(new[] { 5000, 5001 }));

        void ImportPreview_WhenPoolIsRead_ShouldGiveTheReasonInClearText(string pool, string reason) =>
            Assert.That(ClientRules.ImportPreview("metz", [(pool, null)], [Guest(5000, pool)], [], []).Single().Reason, Is.EqualTo(reason));

        void NameOf_WhenCommentIsGiven_ShouldTakeItsFirstLine(string? comment, string code, string expected) =>
            Assert.That(ClientRules.NameOf(comment, code), Is.EqualTo(expected));

        void ActionTitle_WhenActionIsKnownOrNot_ShouldGiveItsFrenchLabel(string action, string expected) =>
            Assert.That(ClientRules.ActionTitle(action), Is.EqualTo(expected));

        void ActionTitle_WhenAClientRunIsRefused_ShouldNotSayLaunched(bool success, string expected) =>
            Assert.That(ClientRules.ActionTitle(AuditActions.ClientRun, success), Is.EqualTo(expected));

        void ClientDatacenters_WhenSettingHasBlanksAndDuplicates_ShouldListEachNameOnce() =>
            Assert.That(ClientRules.ClientDatacenters(" Metz ;; metz, Lyon ,"), Is.EqualTo(new[] { "Metz", "Lyon" }));

        void IsExcludedPool_WhenPoolIsTheLabos_ShouldBeExcluded(string pool, string? laboPool, bool expected) =>
            Assert.That(ClientRules.IsExcludedPool(pool, laboPool is null ? null : [laboPool]), Is.EqualTo(expected));
    }

    private static readonly (string json, string? expected)[] Variable_WhenJsonIsGiven_ShouldReadTheTopLevelValueCases =
    [
        ("{\"app_version\":\"5.1\"}", "5.1"),
        ("{\"app_version\":2025}", "2025"),
        ("{\"app_version\":\"\"}", null),
        ("[]", null),
        ("", null),
        ("{", null),
    ];

    // ------------------------------------------------------------------------------------------- Validation

    private static readonly (string code, bool valid)[] Code_WhenValueIsGiven_ShouldAcceptLowercaseCodesOnlyCases =
    [
        ("acme", true),
        ("a", true),
        ("client_2-b", true),
        ("ACME", false),
        ("-acme", false),
        ("ac me", false),
        ("", false),
        ("abcdefghijabcdefghijabcdefghijabcdefghijx", false),
    ];

    // ------------------------------------------------------------------------------------------- Client datacenters, lab

    private static readonly (string setting, string name, bool expected)[] IsClientDatacenter_WhenSettingListsNames_ShouldMatchWithoutCaseCases =
    [
        ("Metz", "Metz", true),
        ("metz", "Metz", true),
        ("Metz, Metz Lyon ; Test", "Metz Lyon", true),
        ("Metz", "Infra Paris", false),
        ("", "Metz", false),
        ("Metz", "", false),
    ];

    private static AuditEntryDto Entry(long id, string type, string entityId, string action, string? upid = null) =>
        new() { Id = id, EntityType = type, EntityId = entityId, Action = action, Upid = upid, Success = true };

    private static readonly AuditEntryDto[] _History =
    [
        Entry(1, AuditEntityTypes.Client, "acme", AuditActions.ClientImport),
        Entry(2, AuditEntityTypes.Client, "acme", AuditActions.ClientOperation, "UPID:5000"),
        Entry(3, AuditEntityTypes.VirtualMachine, "5000", "Reboot", "UPID:5000"),
        Entry(4, AuditEntityTypes.Client, "acme", AuditActions.ClientOperation, "UPID:5001"),
        Entry(5, AuditEntityTypes.VirtualMachine, "5001", "Reboot", "UPID:5001"),
        Entry(6, AuditEntityTypes.Client, "acme", AuditActions.ClientOperation),
        Entry(7, AuditEntityTypes.Security, "client:acme/5010", AuditActions.AccessDenied),
        Entry(8, AuditEntityTypes.Security, "client:acme/5001", AuditActions.AccessDenied),
        Entry(9, AuditEntityTypes.Security, "client:acme", AuditActions.AccessDenied),
        Entry(10, AuditEntityTypes.Security, "client:acme-sa/5001", AuditActions.AccessDenied),
        Entry(11, AuditEntityTypes.Client, "boreal", AuditActions.ClientImport)
    ];
}
