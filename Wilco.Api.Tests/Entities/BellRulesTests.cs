using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Header bell: rows of each source, the person's panel, readings to forget, short time.</summary>
[TestFixture]
public sealed class BellRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<BellFamily> _All = BellRules.Families.ToHashSet();
    private static readonly IReadOnlySet<BellFamily> _None = new HashSet<BellFamily>();

    private static BellItemDto Item(string key, BellFamily family, DateTimeOffset? at = null) =>
        new() { Key = key, Family = family, Title = key, Link = "/", At = at };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DefaultMuted_WhenClientsFirstRole_ShouldCutInfrastructureFamiliesUntilTheUserChooses", DefaultMuted_WhenClientsFirstRole_ShouldCutInfrastructureFamiliesUntilTheUserChooses),
            ("FromSecrets_WhenEntraSecretSoonOrExpired_ShouldGiveOneAdminLineEach", FromSecrets_WhenEntraSecretSoonOrExpired_ShouldGiveOneAdminLineEach),
            ("FromConnectivity_WhenADatacenterIsDownAndANodeOffline_ShouldGiveALineEach", FromConnectivity_WhenADatacenterIsDownAndANodeOffline_ShouldGiveALineEach),
            ("FromVulnerabilities_WhenSeveralCves_ShouldGiveOneGroupedLineThatDoesNotDrownTheFailures", FromVulnerabilities_WhenSeveralCves_ShouldGiveOneGroupedLineThatDoesNotDrownTheFailures),
            ("FromClientAlerts_WhenAlertsOfEveryCategory_ShouldKeepTheChecksOnly", FromClientAlerts_WhenAlertsOfEveryCategory_ShouldKeepTheChecksOnly),
            ("FromJobs_WhenFailedOkAndRunningJobs_ShouldKeepTheRecentFailuresOnly", FromJobs_WhenFailedOkAndRunningJobs_ShouldKeepTheRecentFailuresOnly),
            ("FromWaitingJobs_WhenAJobWaitsForMyAction_ShouldGiveALineThatLastsWhileItWaits", FromWaitingJobs_WhenAJobWaitsForMyAction_ShouldGiveALineThatLastsWhileItWaits),
            ("FromJobs_WhenWarningJobWithoutFailedStep_ShouldGiveNoAlert", FromJobs_WhenWarningJobWithoutFailedStep_ShouldGiveNoAlert),
            ("FromReminders_WhenTwoVmsOfOneRelocation_ShouldGiveOneLineLeadingToTheRelocation", FromReminders_WhenTwoVmsOfOneRelocation_ShouldGiveOneLineLeadingToTheRelocation),
            ("FromVulnerabilities_WhenOneCriticalCveOnTwoSoftware_ShouldGiveOneLineWithItsVms", FromVulnerabilities_WhenOneCriticalCveOnTwoSoftware_ShouldGiveOneLineWithItsVms),
            ("FromRevocations_WhenMineOrDecided_ShouldKeepThoseToConfirmOnly", FromRevocations_WhenMineOrDecided_ShouldKeepThoseToConfirmOnly),
            ("Build_WhenNewReadAndOldReadLines_ShouldShowNewFirstThenReadKeptDays", Build_WhenNewReadAndOldReadLines_ShouldShowNewFirstThenReadKeptDays),
            ("TaskName_WhenTypeIsKnownOrNot_ShouldUseTheTypeLabelThenTheKeptText", TaskName_WhenTypeIsKnownOrNot_ShouldUseTheTypeLabelThenTheKeptText),
            ("TaskName_WhenTheTargetHasNoName_ShouldGiveItsIdNotTheKeptText", TaskName_WhenTheTargetHasNoName_ShouldGiveItsIdNotTheKeptText),
            ("FromTasks_WhenATaskBelongsToAJob_ShouldLeaveItToTheJob", FromTasks_WhenATaskBelongsToAJob_ShouldLeaveItToTheJob),
            ("Build_WhenAFamilyIsMutedOrOutOfRights_ShouldLeaveItOutOfTheBadge", Build_WhenAFamilyIsMutedOrOutOfRights_ShouldLeaveItOutOfTheBadge),
            ("StaleReads_WhenALineIsGone_ShouldForgetLiveFamiliesAtOnceAndOthersAfterTheirDays", StaleReads_WhenALineIsGone_ShouldForgetLiveFamiliesAtOnceAndOthersAfterTheirDays),
            ("ParseMuted_WhenWrittenThenRead_ShouldGiveTheSameFamiliesAndIgnoreUnknownNames", ParseMuted_WhenWrittenThenRead_ShouldGiveTheSameFamiliesAndIgnoreUnknownNames),
            ("UnreadKeys_WhenAFilterIsChosen_ShouldMarkThatFamilyOnly", UnreadKeys_WhenAFilterIsChosen_ShouldMarkThatFamilyOnly),
            ("FamilyOf_WhenKeysOfEachSource_ShouldReadTheirPrefix", FamilyOf_WhenKeysOfEachSource_ShouldReadTheirPrefix),
            ("FromClientAlerts_WhenTheCertificateLabelChangesNextDay_ShouldKeepTheSameKey", FromClientAlerts_WhenTheCertificateLabelChangesNextDay_ShouldKeepTheSameKey),
            ("FromJobs_WhenTheJobHasAnOperationNumber_ShouldShowTheShortFormLikeTheToast", FromJobs_WhenTheJobHasAnOperationNumber_ShouldShowTheShortFormLikeTheToast),
            ("FromClientAlerts_WhenTheVpnFallsAgain_ShouldGiveANewKey", FromClientAlerts_WhenTheVpnFallsAgain_ShouldGiveANewKey),
            ("SubLine_WhenTheDetailRepeatsTheFamily_ShouldNotSayItTwice", SubLine_WhenTheDetailRepeatsTheFamily_ShouldNotSayItTwice),
            ("FamiliesOpenedBy_WhenARoleOnlySeesTheInfrastructure_ShouldNotOpenAdminNorLabo", FamiliesOpenedBy_WhenARoleOnlySeesTheInfrastructure_ShouldNotOpenAdminNorLabo),
            ("""When_WhenAgesOfALine_ShouldGiveAShortTime (0.5, "à l'instant")""", () => When_WhenAgesOfALine_ShouldGiveAShortTime(0.5, "à l'instant")),
            ("""When_WhenAgesOfALine_ShouldGiveAShortTime (4, "il y a 4 min")""", () => When_WhenAgesOfALine_ShouldGiveAShortTime(4, "il y a 4 min")),
            ("""When_WhenAgesOfALine_ShouldGiveAShortTime (118, "13:02")""", () => When_WhenAgesOfALine_ShouldGiveAShortTime(118, "13:02")),
            ("""When_WhenAgesOfALine_ShouldGiveAShortTime (20 * 60 + 20, "hier 18:40")""", () => When_WhenAgesOfALine_ShouldGiveAShortTime(20 * 60 + 20, "hier 18:40")),
            ("""When_WhenAgesOfALine_ShouldGiveAShortTime (3 * 24 * 60, "20/10")""", () => When_WhenAgesOfALine_ShouldGiveAShortTime(3 * 24 * 60, "20/10")));

        void FromSecrets_WhenEntraSecretSoonOrExpired_ShouldGiveOneAdminLineEach()
        {
            SignInProviderDto Provider(string id, SecretExpiryState state, int? days, SignInProviderKind kind = SignInProviderKind.Entra, bool enabled = true) => new()
            {
                Id = id, Kind = kind, ButtonName = "Microsoft", Enabled = enabled, SecretExpiry = state, SecretDaysLeft = days,
                SecretExpiresOn = days is { } d ? new DateOnly(2026, 10, 23).AddDays(d) : null
            };

            var items = BellRules.FromSecrets([
                Provider("a", SecretExpiryState.Expired, -3), Provider("b", SecretExpiryState.Soon, 10), Provider("c", SecretExpiryState.Soon, 0),
                Provider("d", SecretExpiryState.Valid, 200), Provider("e", SecretExpiryState.Expired, -1, SignInProviderKind.Google), Provider("f", SecretExpiryState.Expired, -1, enabled: false)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Title), Is.EqualTo(new[]
                {
                    "Secret Entra ID expiré : Microsoft", "Secret Entra ID de Microsoft : expire dans 10 j", "Secret Entra ID de Microsoft : expire aujourd'hui"
                }), "ni valable, ni un autre fournisseur, ni un fournisseur désactivé");
                Assert.That(items.Select(i => i.Family), Is.All.EqualTo(BellFamily.Admin));
                Assert.That(items.Select(i => i.Tone), Is.EqualTo(new[] { BellTone.Danger, BellTone.Warning, BellTone.Warning }));
                Assert.That(items[0].Key, Is.EqualTo("admin:secret:a:2026-10-20"), "la date dans la clé : un secret remplacé sonne de nouveau");
                Assert.That(BellRules.FamilyOf(items[0].Key), Is.EqualTo(BellFamily.Admin));
                Assert.That(items[0].Link, Does.StartWith("/settings?g=").And.EndWith("#sp-sec-connexion"));
            });
        }

        void FromConnectivity_WhenADatacenterIsDownAndANodeOffline_ShouldGiveALineEach()
        {
            var statuses = new InfraStatusDto[]
            {
                new() { Id = "paris", Name = "Paris DC1", State = InfraState.Degraded, NodesOffline = ["pve-node-03"] },
                new()
                {
                    Id = "lyon", Name = "Lyon", State = InfraState.Down,
                    Issues = [new() { Kind = ConnectivityIssueKind.Unreachable, Severity = InfraState.Down, Text = "injoignable" }], NodesOffline = ["pve-l1"]
                },
                new() { Id = "pbs", Name = "PBS", Kind = EndpointKind.Pbs, State = InfraState.Up }
            };

            var items = BellRules.FromConnectivity(statuses);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Title), Is.EqualTo(new[] { "pve-node-03 injoignable", "Lyon injoignable" }), "un datacenter injoignable : ses nœuds n'y sont pas");
                Assert.That(items[0].Detail, Is.EqualTo("Paris DC1"));
                Assert.That(items[0].Link, Is.EqualTo(AppLinks.Node("paris", "pve-node-03")));
            });
        }

        void FromVulnerabilities_WhenSeveralCves_ShouldGiveOneGroupedLineThatDoesNotDrownTheFailures()
        {
            // 48 of the bell's 50 rows are vulnerabilities: they must not drown the failures.
            var cves = Enumerable.Range(1, 48).Select(i => new VulnerabilityDto { Id = $"CVE-2026-{i:0000}", Score = 9 + i / 100.0, Severity = VulnerabilitySeverity.Critical, Exploited = i <= 3 }).ToList();
            var software = new VulnerableSoftwareDto[] { new() { Name = "Windows Server", Vulnerabilities = cves, Guests = [new() { DatacenterId = "labo", VmId = 213 }] } };

            var items = BellRules.FromVulnerabilities(software);
            var more = BellRules.FromVulnerabilities([.. software, new VulnerableSoftwareDto { Name = "curl", Vulnerabilities = [new VulnerabilityDto { Id = "CVE-2026-9999", Score = 9.1, Severity = VulnerabilitySeverity.Critical }] }]);

            Assert.Multiple(() =>
            {
                Assert.That(items, Has.Count.EqualTo(1));
                Assert.That(items[0].Title, Is.EqualTo("48 failles CVE critiques"));
                Assert.That(items[0].Detail, Does.StartWith("exploitées : 3 · la plus grave : CVE-2026-0003"));
                Assert.That(items[0].Link, Is.EqualTo("/reports/vulnerabilities"));
                Assert.That(items[0].Key, Does.StartWith("vuln:group:"));
                Assert.That(BellRules.FamilyOf(items[0].Key), Is.EqualTo(BellFamily.Vulnerabilities));
                Assert.That(BellRules.FromVulnerabilities(software)[0].Key, Is.EqualTo(items[0].Key), "même liste : même clé, la lecture se garde");
                Assert.That(more.Single().Key, Is.Not.EqualTo(items[0].Key), "une nouvelle faille : la ligne sonne de nouveau");
            });
        }

        void FromClientAlerts_WhenAlertsOfEveryCategory_ShouldKeepTheChecksOnly()
        {
            var alerts = new ClientAlertItemDto[]
            {
                new() { Code = "boreal", Name = "Boréal", Category = ClientAlertCategory.Check, Kind = ClientAlertsBoard.VpnKind, Label = "VPN coupé", Tab = "controles", Since = _Now.AddMinutes(-4) },
                new() { Code = "acme", Name = "ACME", Category = ClientAlertCategory.Check, Kind = ClientAlertsBoard.CertificateKind, Label = "certificat : 23 j restants", Tab = "controles" },
                new() { Code = "cobalt", Name = "Cobalt", Category = ClientAlertCategory.Backup, Kind = "BackupOld", Label = "sauvegarde", Tab = "synthese" },
                new() { Code = "cobalt", Name = "Cobalt", Category = ClientAlertCategory.VmStopped, Kind = "VmStopped", Label = "arrêtée", Tab = "synthese" }
            };

            var items = BellRules.FromClientAlerts(alerts);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Title), Is.EqualTo(new[] { "Boréal : VPN coupé", "ACME : certificat, 23 j restants" }));
                Assert.That(items[0].Tone, Is.EqualTo(BellTone.Danger));
                Assert.That(items[1].Tone, Is.EqualTo(BellTone.Warning));
                Assert.That(items[0].Link, Is.EqualTo(AppLinks.Client("boreal", "controles")));
                Assert.That(items.All(i => i.Family == BellFamily.Clients), Is.True);
            });
        }

        void FromWaitingJobs_WhenAJobWaitsForMyAction_ShouldGiveALineThatLastsWhileItWaits()
        {
            JobSummaryDto Job(string id, JobState state) => new()
            {
                Id = id, Tool = "maintenance", Title = "Maintenance de pve1", DatacenterId = "paris", DatacenterName = "Paris DC1", RequestedBy = "claude",
                State = state, StartedAt = _Now.AddDays(-3)
            };

            var items = BellRules.FromWaitingJobs([Job("w", JobState.Waiting), Job("r", JobState.Running), Job("e", JobState.Error)]);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Key), Is.EqualTo(new[] { "tasks:wait:w" }), "ni date limite ni autre état");
                Assert.That(items[0].Title, Is.EqualTo("À vous d'agir : Maintenance de pve1"));
                Assert.That(items[0].Link, Is.EqualTo(JobRules.PagePath("w")));
                Assert.That(BellRules.FamilyOf(items[0].Key), Is.EqualTo(BellFamily.Tasks));
            });
        }

        void FromJobs_WhenFailedOkAndRunningJobs_ShouldKeepTheRecentFailuresOnly()
        {
            JobSummaryDto Job(string id, JobState state, DateTimeOffset? ended) => new()
            {
                Id = id, Tool = "backup", Title = "Sauvegarde de db-01", DatacenterId = "paris", DatacenterName = "Paris DC1", RequestedBy = "dev",
                State = state, StartedAt = _Now.AddHours(-1), EndedAt = ended, OperationNumber = "26A-42", FailedCount = state == JobState.Warning ? 1 : 0
            };

            var items = BellRules.FromJobs(
                [Job("a", JobState.Error, _Now.AddMinutes(-10)), Job("b", JobState.Ok, _Now), Job("c", JobState.Running, null), Job("d", JobState.Error, _Now.AddDays(-9)),
                    Job("e", JobState.Interrupted, _Now), Job("f", JobState.Warning, _Now)], _Now.AddDays(-7));

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Key), Is.EqualTo(new[] { "tasks:job:a", "tasks:job:e", "tasks:job:f" }));
                Assert.That(items[0].Title, Is.EqualTo("Échec : Sauvegarde de db-01"));
                Assert.That(items[0].Detail, Is.EqualTo("Paris DC1 · 26A-42"));
                Assert.That(items[0].Link, Is.EqualTo(JobRules.PagePath("a")));
                Assert.That(items[1].Title, Does.StartWith("Interrompu"));
                Assert.That(items[2].Title, Is.EqualTo("En partie en échec : Sauvegarde de db-01"));
                Assert.That(items[2].Tone, Is.EqualTo(BellTone.Warning));
            });
        }

        void FromJobs_WhenWarningJobWithoutFailedStep_ShouldGiveNoAlert()
        {
            // Every "Create VM" ended "With warnings" (IP not read yet, task with WARNINGS), all its steps
            // successful, and the bell screamed "Partly failed".
            JobSummaryDto Job(string id, int failed) => new()
            {
                Id = id, Tool = ToolIds.NewVm, Title = "Créer VM d13a-01", DatacenterId = "paris", DatacenterName = "Paris DC1", RequestedBy = "dev",
                State = JobState.Warning, StartedAt = _Now.AddMinutes(-5), EndedAt = _Now, StepCount = 4, DoneCount = 4, FailedCount = failed
            };

            var items = BellRules.FromJobs([Job("ok-with-remark", 0), Job("partial", 1)], _Now.AddDays(-7));

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Key), Is.EqualTo(new[] { "tasks:job:partial" }));
                Assert.That(items[0].Title, Is.EqualTo("En partie en échec : Créer VM d13a-01"));
                Assert.That(items[0].Tone, Is.EqualTo(BellTone.Warning));
            });
        }

        void FromReminders_WhenTwoVmsOfOneRelocation_ShouldGiveOneLineLeadingToTheRelocation()
        {
            RelocationDto Kept(long id, string name, DateTimeOffset reminder) => new()
            {
                Id = id, JobId = "job-1", SourceId = "paris", SourceName = "Paris DC1", Name = name, DestinationId = "lyon", DestinationName = "Lyon",
                StartedAt = _Now.AddDays(-7), FinishedAt = _Now.AddDays(-7), ReminderAt = reminder
            };

            var items = BellRules.FromReminders([Kept(1, "web-01", _Now.AddHours(-1)), Kept(2, "web-02", _Now.AddHours(-1))], _Now);
            var later = BellRules.FromReminders([Kept(1, "web-01", _Now.AddDays(7)), Kept(2, "web-02", _Now.AddDays(7))], _Now.AddDays(7));

            Assert.Multiple(() =>
            {
                Assert.That(items, Has.Count.EqualTo(1));
                Assert.That(items[0].Title, Is.EqualTo("2 VM d'origine arrêtées depuis 7 jours"));
                Assert.That(items[0].Link, Is.EqualTo(JobRules.PagePath("job-1")));
                Assert.That(later[0].Key, Is.Not.EqualTo(items[0].Key), "« Garder 7 jours de plus » : le rappel suivant sonne de nouveau");
            });
        }

        void FromVulnerabilities_WhenOneCriticalCveOnTwoSoftware_ShouldGiveOneLineWithItsVms()
        {
            var critical = new VulnerabilityDto { Id = "CVE-2026-41872", Score = 9.8, Severity = VulnerabilitySeverity.Critical, Exploited = true };
            var high = new VulnerabilityDto { Id = "CVE-2026-1111", Score = 7.5, Severity = VulnerabilitySeverity.High };
            var software = new VulnerableSoftwareDto[]
            {
                new() { Name = "openssl", Vulnerabilities = [critical, high], Guests = [new() { DatacenterId = "paris", VmId = 101 }, new() { DatacenterId = "paris", VmId = 102 }] },
                new() { Name = "openssl", Vulnerabilities = [critical], Guests = [new() { DatacenterId = "paris", VmId = 102 }, new() { DatacenterId = "lyon", VmId = 101 }] }
            };

            var item = BellRules.FromVulnerabilities(software).Single();

            Assert.Multiple(() =>
            {
                Assert.That(item.Key, Is.EqualTo("vuln:CVE-2026-41872"), "haute et non exploitée : pas de cloche");
                Assert.That(item.Title, Is.EqualTo("CVE-2026-41872 critique : openssl sur 3 VM"));
                Assert.That(item.Detail, Is.EqualTo("score 9,8 · exploitée"));
            });
        }

        void FromRevocations_WhenMineOrDecided_ShouldKeepThoseToConfirmOnly()
        {
            AdminRevocationDto Request(string id, bool mine, AdminRevocationStatus status, AdminGesture gesture = AdminGesture.RoleRevoke) => new()
            {
                Id = id, Gesture = gesture, RoleName = "Administrateur", PrincipalName = "julie.martin", RequestedByName = "karim@example.net",
                GroupName = "wilco-admins", Mine = mine, Status = status, RequestedAt = _Now
            };

            var items = BellRules.FromRevocations([Request("r1", false, AdminRevocationStatus.Pending), Request("r2", true, AdminRevocationStatus.Pending),
                Request("r3", false, AdminRevocationStatus.Confirmed), Request("r4", false, AdminRevocationStatus.Pending, AdminGesture.GroupArrival),
                Request("r5", true, AdminRevocationStatus.Pending, AdminGesture.GroupArrival)]);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Key), Is.EqualTo(new[] { "admin:r1", "admin:r4" }), "ni la mienne (la personne ne s'accepte pas), ni la traitée");
                Assert.That(items[0].Title, Is.EqualTo("karim demande le retrait du rôle Administrateur de julie.martin"));
                Assert.That(items[0].Link, Is.EqualTo("/rights"));
                Assert.That(items[0].Actions, Is.Empty, "un retrait garde sa fenêtre de confirmation dans Droits");
                Assert.That(items[1].Title, Is.EqualTo("julie.martin demande l'accès Administrateur"));
                Assert.That(items[1].Link, Is.EqualTo("/rights?request=r4"));
                Assert.That(items[1].Actions.Select(a => (a.Kind, a.Target, a.Primary)),
                    Is.EqualTo(new[] { (BellActionKind.AccessAccept, "r4", true), (BellActionKind.AccessRefuse, "r4", false) }));
            });
        }

        void Build_WhenNewReadAndOldReadLines_ShouldShowNewFirstThenReadKeptDays()
        {
            var items = new[]
            {
                Item("nodes:a", BellFamily.Nodes, _Now.AddMinutes(-2)), Item("tasks:b", BellFamily.Tasks, _Now.AddMinutes(-30)),
                Item("clients:c", BellFamily.Clients, _Now.AddDays(-1)), Item("vuln:d", BellFamily.Vulnerabilities), Item("vuln:e", BellFamily.Vulnerabilities)
            };
            var reads = new Dictionary<string, DateTimeOffset> { ["clients:c"] = _Now.AddHours(-1), ["vuln:d"] = _Now.AddDays(-8) };

            var bell = BellRules.Build(items, reads, _All, _None, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(bell.Items.Select(i => i.Key), Is.EqualTo(new[] { "nodes:a", "tasks:b", "vuln:e", "clients:c" }), "lue il y a 8 jours : plus montrée");
                Assert.That(bell.New, Is.EqualTo(3));
                Assert.That(bell.Families.Single(f => f.Family == BellFamily.Clients), Is.EqualTo(new BellFamilyDto { Family = BellFamily.Clients, Allowed = true, New = 0, Total = 1 }));
            });
        }

        void TaskName_WhenTypeIsKnownOrNot_ShouldUseTheTypeLabelThenTheKeptText() =>
            Assert.Multiple(() =>
            {
                Assert.That(BellRules.TaskName(new TaskDto { Upid = "U", Node = "pve1", DatacenterId = "p", DatacenterName = "P", Type = "qmstart", TargetName = "web-01", Description = "Start web-01" }), Is.EqualTo("Démarrer web-01"));
                Assert.That(BellRules.TaskName(new TaskDto { Upid = "U", Node = "pve1", DatacenterId = "p", DatacenterName = "P", Type = "exotic", TargetName = "web-01", Description = "Texte gardé" }), Is.EqualTo("Texte gardé"));
                Assert.That(BellRules.TaskName(new TaskDto { Upid = "U", Node = "pve1", DatacenterId = "p", DatacenterName = "P", Type = "exotic", TargetName = "web-01" }), Is.EqualTo("exotic web-01"));
            });

        void TaskName_WhenTheTargetHasNoName_ShouldGiveItsIdNotTheKeptText() =>
            Assert.Multiple(() =>
            {
                Assert.That(BellRules.TaskName(new TaskDto { Upid = "U", Node = "pve1", DatacenterId = "p", DatacenterName = "P", Type = "qmstart", TargetId = "5031", Description = "Démarrer web-demo2" }), Is.EqualTo("Démarrer 5031"), "la langue de la personne, pas le texte gardé");
                Assert.That(BellRules.TaskName(new TaskDto { Upid = "U", Node = "pve1", DatacenterId = "p", DatacenterName = "P", Type = "qmigrate", TargetId = "5030" }), Is.EqualTo("Migration 5030"));
                Assert.That(BellRules.TaskName(new TaskDto { Upid = "U", Node = "pve1", DatacenterId = "p", DatacenterName = "P", Type = "qmstart" }), Is.EqualTo("Démarrer"));
            });

        void FromTasks_WhenATaskBelongsToAJob_ShouldLeaveItToTheJob()
        {
            TaskDto Task(string upid, TaskState state, string? job) => new()
            {
                Upid = upid, DatacenterId = "paris", DatacenterName = "Paris DC1", Node = "pve1", Type = "qmstart", Description = "Démarrer web-01", State = state,
                JobId = job, StartedAt = _Now.AddMinutes(-3), EndedAt = _Now.AddMinutes(-2)
            };

            var items = BellRules.FromTasks([Task("U1", TaskState.Error, null), Task("U2", TaskState.Error, "job"), Task("U3", TaskState.Ok, null)], _Now.AddDays(-7));

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Key), Is.EqualTo(new[] { "tasks:task:U1" }));
                Assert.That(items[0].Title, Is.EqualTo("Échec : Démarrer"), "nom du type, dans la langue de la personne (comme le titre d'un job)");
                Assert.That(items[0].Link, Is.EqualTo(TaskLinks.Href("paris", "U1")));
            });
        }

        void Build_WhenAFamilyIsMutedOrOutOfRights_ShouldLeaveItOutOfTheBadge()
        {
            var items = new[] { Item("nodes:a", BellFamily.Nodes), Item("admin:b", BellFamily.Admin), Item("tasks:c", BellFamily.Tasks) };
            var allowed = new HashSet<BellFamily> { BellFamily.Nodes, BellFamily.Tasks, BellFamily.Clients };

            var bell = BellRules.Build(items, new Dictionary<string, DateTimeOffset>(), allowed, new HashSet<BellFamily> { BellFamily.Nodes }, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(bell.Items.Select(i => i.Key), Is.EqualTo(new[] { "tasks:c" }));
                Assert.That(bell.New, Is.EqualTo(1));
                Assert.That(bell.Families.Single(f => f.Family == BellFamily.Admin).Allowed, Is.False);
                Assert.That(bell.Families.Single(f => f.Family == BellFamily.Nodes).Followed, Is.False);
            });
        }

        void StaleReads_WhenALineIsGone_ShouldForgetLiveFamiliesAtOnceAndOthersAfterTheirDays()
        {
            var reads = new (string, BellFamily, DateTimeOffset)[]
            {
                ("nodes:back", BellFamily.Nodes, _Now.AddHours(-1)), ("nodes:still", BellFamily.Nodes, _Now.AddHours(-1)),
                ("vuln:fixed-recent", BellFamily.Vulnerabilities, _Now.AddDays(-2)), ("vuln:fixed-old", BellFamily.Vulnerabilities, _Now.AddDays(-30)),
                ("clients:unread-source", BellFamily.Clients, _Now.AddDays(-30))
            };
            var readFamilies = new HashSet<BellFamily> { BellFamily.Nodes, BellFamily.Vulnerabilities };

            var stale = BellRules.StaleReads(reads, ["nodes:still"], readFamilies, 7, _Now);

            Assert.That(stale, Is.EquivalentTo(new[] { "nodes:back", "vuln:fixed-old" }), "source des clients en échec : ses lectures restent");
        }

        void ParseMuted_WhenWrittenThenRead_ShouldGiveTheSameFamiliesAndIgnoreUnknownNames()
        {
            var text = BellRules.FormatMuted([BellFamily.Vulnerabilities, BellFamily.Nodes, BellFamily.Nodes]);

            Assert.Multiple(() =>
            {
                Assert.That(text, Is.EqualTo("Vulnerabilities,Nodes"));
                Assert.That(BellRules.ParseMuted(text + ",Inconnue,99"), Is.EquivalentTo(new[] { BellFamily.Vulnerabilities, BellFamily.Nodes }));
                Assert.That(BellRules.ParseMuted(null), Is.Empty);
            });
        }

        void UnreadKeys_WhenAFilterIsChosen_ShouldMarkThatFamilyOnly()
        {
            var bell = BellRules.Build([Item("clients:a", BellFamily.Clients), Item("clients:b", BellFamily.Clients), Item("nodes:c", BellFamily.Nodes)],
                new Dictionary<string, DateTimeOffset> { ["clients:b"] = _Now }, _All, _None, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(BellRules.UnreadKeys(bell, BellFamily.Clients), Is.EqualTo(new[] { "clients:a" }));
                Assert.That(BellRules.UnreadKeys(bell, null), Is.EquivalentTo(new[] { "clients:a", "nodes:c" }));
            });
        }

        void FamilyOf_WhenKeysOfEachSource_ShouldReadTheirPrefix()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BellRules.FamilyOf("tasks:job:a"), Is.EqualTo(BellFamily.Tasks));
                Assert.That(BellRules.FamilyOf("vuln:CVE-1"), Is.EqualTo(BellFamily.Vulnerabilities));
                Assert.That(BellRules.FamilyOf("autre:x"), Is.Null);
            });
        }

        void FromClientAlerts_WhenTheCertificateLabelChangesNextDay_ShouldKeepTheSameKey()
        {
            ClientAlertItemDto Certificate(int days) => new()
            {
                Code = "acme", Name = "ACME", Category = ClientAlertCategory.Check, Kind = ClientAlertsBoard.CertificateKind, Label = $"certificat, {days} j restants",
                Tab = "controles"
            };

            Assert.That(BellRules.FromClientAlerts([Certificate(23)])[0].Key, Is.EqualTo(BellRules.FromClientAlerts([Certificate(22)])[0].Key));
        }

        void FromJobs_WhenTheJobHasAnOperationNumber_ShouldShowTheShortFormLikeTheToast()
        {
            var job = new JobSummaryDto
            {
                Id = "a", Tool = "backup", Title = "Mise à jour de pbs1", DatacenterId = "labo", DatacenterName = "Labo", RequestedBy = "dev", State = JobState.Error,
                StartedAt = _Now.AddHours(-1), EndedAt = _Now, OperationNumber = "12811.26A-108"
            };

            Assert.That(BellRules.FromJobs([job], _Now.AddDays(-7))[0].Detail, Is.EqualTo("Labo · 26A-108"));
        }

        void DefaultMuted_WhenClientsFirstRole_ShouldCutInfrastructureFamiliesUntilTheUserChooses()
        {
            var allowed = new HashSet<BellFamily> { BellFamily.Tasks, BellFamily.Clients, BellFamily.Vulnerabilities, BellFamily.Nodes };
            Assert.Multiple(() =>
            {
                Assert.That(BellRules.DefaultMuted(true, allowed), Is.EquivalentTo(new[] { BellFamily.Vulnerabilities, BellFamily.Nodes }));
                Assert.That(BellRules.DefaultMuted(false, allowed), Is.Empty);
                Assert.That(BellRules.DefaultMuted(true, new HashSet<BellFamily> { BellFamily.Tasks }), Is.Empty);
                Assert.That(UiAccess.ClientsFirst(true, false), Is.True);
                Assert.That(UiAccess.ClientsFirst(true, true), Is.False);
            });
        }

        void FromClientAlerts_WhenTheVpnFallsAgain_ShouldGiveANewKey()
        {
            ClientAlertItemDto Vpn(DateTimeOffset since) => new()
            {
                Code = "boreal", Name = "Boréal", Category = ClientAlertCategory.Check, Kind = ClientAlertsBoard.VpnKind, Label = "VPN coupé", Tab = "controles", Since = since
            };

            Assert.That(BellRules.FromClientAlerts([Vpn(_Now.AddDays(-2))])[0].Key, Is.Not.EqualTo(BellRules.FromClientAlerts([Vpn(_Now)])[0].Key));
        }

        void SubLine_WhenTheDetailRepeatsTheFamily_ShouldNotSayItTwice() => Assert.Multiple(() =>
        {
            Assert.That(BellRules.SubLine("Labo", "Labo", "il y a 1 min"), Is.EqualTo("Labo · il y a 1 min"));
            Assert.That(BellRules.SubLine("Nœuds", "pve-paris", "il y a 1 min"), Is.EqualTo("Nœuds · pve-paris · il y a 1 min"));
        });

        void FamiliesOpenedBy_WhenARoleOnlySeesTheInfrastructure_ShouldNotOpenAdminNorLabo() => Assert.Multiple(() =>
        {
            Assert.That(BellRules.FamiliesOpenedBy([Capabilities.Infrastructure]),
                Is.EquivalentTo(new[] { BellFamily.Tasks, BellFamily.Vulnerabilities, BellFamily.Nodes, BellFamily.Backups, BellFamily.Operations }));
            Assert.That(BellRules.FamiliesOpenedBy([Capabilities.RightsManage, Capabilities.LaboUse]), Does.Contain(BellFamily.Admin).And.Contain(BellFamily.Labo));
        });

        void When_WhenAgesOfALine_ShouldGiveAShortTime(double minutes, string expected) =>
            Assert.That(BellRules.When(_Now.AddMinutes(-minutes), _Now, TimeZoneInfo.Utc), Is.EqualTo(expected));
    }
}
