using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Checks of a client: service families, thresholds, versions, rows of "Check all", home summary.</summary>
[TestFixture]
public sealed class ClientCheckRulesTests
{
    private const string Families = "API=api;Base=mariadb,mysql,sql,base,db;Web=app,web,http";
    private static readonly DateTimeOffset _Now = new(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LinesAndSummary_ShouldGiveEveryCheckAndSeparateVpnAndCertificate", LinesAndSummary_ShouldGiveEveryCheckAndSeparateVpnAndCertificate),
            ("Monitors_WhenTagNamesTheClient_ShouldBelongToItWhateverItsGroup", Monitors_WhenTagNamesTheClient_ShouldBelongToItWhateverItsGroup),
            ("RestoreTest_WhenTheLatestTaskFailed_ShouldKeepTheLatestSuccessfulOne", RestoreTest_WhenTheLatestTaskFailed_ShouldKeepTheLatestSuccessfulOne),
            ("CertificateLevel_ShouldFollowThresholdsValidityAndDns", CertificateLevel_ShouldFollowThresholdsValidityAndDns),
            ("CompareVersions_ShouldCompareNumericPartsAsNumbers", CompareVersions_ShouldCompareNumericPartsAsNumbers),
            ("ServicesLevel_ShouldBeTheWorstMonitor", ServicesLevel_ShouldBeTheWorstMonitor),
            ("RestoreTest_WhenNoSuccessfulTask_ShouldBeNeverTestedInGrey", RestoreTest_WhenNoSuccessfulTask_ShouldBeNeverTestedInGrey),
            ("BackupLevel_ShouldFollowTheHealthThreshold", BackupLevel_ShouldFollowTheHealthThreshold),
            ("Version_ShouldProposeAnUpdateOnlyWhenBehind", Version_ShouldProposeAnUpdateOnlyWhenBehind),
            ("""Family_ShouldTakeTheFirstFamilyWithAWordInTheName ("acme · app", "Web")""", () => Family_ShouldTakeTheFirstFamilyWithAWordInTheName("acme · app", "Web")),
            ("""Family_ShouldTakeTheFirstFamilyWithAWordInTheName ("acme · MariaDB", "Base")""", () => Family_ShouldTakeTheFirstFamilyWithAWordInTheName("acme · MariaDB", "Base")),
            ("""Family_ShouldTakeTheFirstFamilyWithAWordInTheName ("acme · API app", "API")""", () => Family_ShouldTakeTheFirstFamilyWithAWordInTheName("acme · API app", "API")),
            ("""Family_ShouldTakeTheFirstFamilyWithAWordInTheName ("acme · Partage SMB", null)""", () => Family_ShouldTakeTheFirstFamilyWithAWordInTheName("acme · Partage SMB", null)),
            ("CertificateLevel_WhenCriticalIsAboveWarning_ShouldUseTheWarningThreshold", CertificateLevel_WhenCriticalIsAboveWarning_ShouldUseTheWarningThreshold),
            ("DiskLevel_ShouldFollowThresholds (0.5, ClientCheckLevel.Ok)", () => DiskLevel_ShouldFollowThresholds(0.5, ClientCheckLevel.Ok)),
            ("DiskLevel_ShouldFollowThresholds (0.85, ClientCheckLevel.Warning)", () => DiskLevel_ShouldFollowThresholds(0.85, ClientCheckLevel.Warning)),
            ("DiskLevel_ShouldFollowThresholds (0.95, ClientCheckLevel.Critical)", () => DiskLevel_ShouldFollowThresholds(0.95, ClientCheckLevel.Critical)),
            ("RestoreTest_WhenOlderThanTheThreshold_ShouldBeOrange (90, ClientCheckLevel.Ok)", () => RestoreTest_WhenOlderThanTheThreshold_ShouldBeOrange(90, ClientCheckLevel.Ok)),
            ("RestoreTest_WhenOlderThanTheThreshold_ShouldBeOrange (91, ClientCheckLevel.Warning)", () => RestoreTest_WhenOlderThanTheThreshold_ShouldBeOrange(91, ClientCheckLevel.Warning)));

        void LinesAndSummary_ShouldGiveEveryCheckAndSeparateVpnAndCertificate()
        {
            var checks = new ClientChecksDto
            {
                Code = "acme", ReadAt = _Now,
                Vpn = new ClientVpnDto { Level = ClientCheckLevel.Critical, State = ClientVpnState.TunnelDown, CheckedAt = _Now },
                Certificate = new ClientCertificateDto { Level = ClientCheckLevel.Warning, DaysLeft = 23 },
                Disks = new ClientDisksDto { Level = ClientCheckLevel.Warning },
                Services = new ClientServicesDto { Level = ClientCheckLevel.Critical },
                Version = new ClientVersionDto { Level = ClientCheckLevel.Ok }
            };

            var lines = ClientCheckRules.Lines(checks);
            var summary = ClientCheckRules.Summary(checks);

            Assert.Multiple(() =>
            {
                Assert.That(lines.Select(l => l.Kind), Is.EqualTo(Enum.GetValues<ClientCheckKind>()));
                Assert.That(summary is { Vpn: ClientCheckLevel.Critical, VpnState: ClientVpnState.TunnelDown, CertificateDays: 23 }, Is.True);
                Assert.That(summary.Others.Select(o => o.Kind), Is.EqualTo(new[] { ClientCheckKind.Disks }), "services comptés par les sondes de l'accueil");
                Assert.That(ClientCheckRules.VpnDown(summary), Is.True);
                Assert.That(ClientCheckRules.CertificateExpiring(summary, 30), Is.True);
                Assert.That(ClientCheckRules.CertificateExpiring(summary, 20), Is.False);
                Assert.That(ClientCheckRules.Worst([ClientCheckLevel.Ok, ClientCheckLevel.Unknown, ClientCheckLevel.Warning]), Is.EqualTo(ClientCheckLevel.Warning));
            });
        }

        void Monitors_WhenTagNamesTheClient_ShouldBelongToItWhateverItsGroup()
        {
            var client = new ClientDto { Code = "acme", Name = "ACME Industrie", DatacenterId = "metz", Pool = "acme" };
            UptimeMonitorDto[] monitors =
            [
                new() { Id = 1, Name = "acme · app", GroupName = "ACME Industrie" },
                new() { Id = 2, Name = "Portail clients", GroupName = "Commun", Tags = [new UptimeTagDto("client", "acme")] },
                new() { Id = 3, Name = "Portail boreal", GroupName = "Commun", Tags = [new UptimeTagDto("client", "boreal")] }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientRules.Monitors(monitors, client, "client").Select(m => m.Id), Is.EqualTo(new[] { 1, 2 }));
                Assert.That(ClientRules.Monitors(monitors, client).Select(m => m.Id), Is.EqualTo(new[] { 1 }), "sans étiquette réglée : filtre seul");
            });
        }

        void RestoreTest_WhenTheLatestTaskFailed_ShouldKeepTheLatestSuccessfulOne()
        {
            var success = _Now.AddDays(-12).AddHours(-5);
            var test = ClientCheckRules.RestoreTest(
                [RestoreTask(7, SemaphoreTaskStatus.Error, _Now.AddDays(-1)), RestoreTask(5, SemaphoreTaskStatus.Success, success),
                    RestoreTask(2, SemaphoreTaskStatus.Success, _Now.AddDays(-40)), RestoreTask(8, SemaphoreTaskStatus.Running, _Now)], _Now, 90);

            Assert.Multiple(() =>
            {
                Assert.That(test.TaskId, Is.EqualTo(5));
                Assert.That(test.LastSuccess, Is.EqualTo(success));
                Assert.That(test.Days, Is.EqualTo(12), "jours entiers écoulés");
                Assert.That(test.Level, Is.EqualTo(ClientCheckLevel.Ok));
            });
        }

        void CertificateLevel_ShouldFollowThresholdsValidityAndDns()
        {
            var fautes = new List<string>();
            foreach (var (days, valid, dns, expected) in CertificateLevel_ShouldFollowThresholdsValidityAndDnsCases)
            {
                try { Check(days, valid, dns, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({days}, {valid}, {dns}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(int? days, bool? valid, bool? dns, ClientCheckLevel expected)
            {
                Assert.That(ClientCheckRules.CertificateLevel(days, valid, dns, warningDays: 30, criticalDays: 7), Is.EqualTo(expected));
            }
        }

        void CompareVersions_ShouldCompareNumericPartsAsNumbers()
        {
            var fautes = new List<string>();
            foreach (var (left, right, sign) in CompareVersions_ShouldCompareNumericPartsAsNumbersCases)
            {
                try { Check(left, right, sign); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({left}, {right}, {sign}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? left, string? right, int sign)
            {
                Assert.That(Math.Sign(ClientCheckRules.CompareVersions(left, right)), Is.EqualTo(sign));
            }
        }

        void ServicesLevel_ShouldBeTheWorstMonitor()
        {
            ClientServiceDto Service(UptimeStatus status) => new() { Status = status };

            Assert.Multiple(() =>
            {
                Assert.That(ClientCheckRules.ServicesLevel([]), Is.EqualTo(ClientCheckLevel.Unknown));
                Assert.That(ClientCheckRules.ServicesLevel([Service(UptimeStatus.Up), Service(UptimeStatus.Maintenance)]), Is.EqualTo(ClientCheckLevel.Ok));
                Assert.That(ClientCheckRules.ServicesLevel([Service(UptimeStatus.Up), Service(UptimeStatus.Pending)]), Is.EqualTo(ClientCheckLevel.Warning));
                Assert.That(ClientCheckRules.ServicesLevel([Service(UptimeStatus.Pending), Service(UptimeStatus.Down)]), Is.EqualTo(ClientCheckLevel.Critical));
            });
        }

        void RestoreTest_WhenNoSuccessfulTask_ShouldBeNeverTestedInGrey()
        {
            var test = ClientCheckRules.RestoreTest([RestoreTask(4, SemaphoreTaskStatus.Error, _Now.AddDays(-3))], _Now, 90);

            Assert.Multiple(() =>
            {
                Assert.That(test.Level, Is.EqualTo(ClientCheckLevel.Unknown));
                Assert.That(test.LastSuccess, Is.Null);
                Assert.That(test.Days, Is.Null);
                Assert.That(test.WarningDays, Is.EqualTo(90));
            });
        }

        void BackupLevel_ShouldFollowTheHealthThreshold()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientCheckRules.BackupLevel(true, null, _Now, 7), Is.EqualTo(ClientCheckLevel.Critical));
                Assert.That(ClientCheckRules.BackupLevel(true, _Now.AddDays(-9), _Now, 7), Is.EqualTo(ClientCheckLevel.Warning));
                Assert.That(ClientCheckRules.BackupLevel(true, _Now.AddHours(-10), _Now, 7), Is.EqualTo(ClientCheckLevel.Ok));
                Assert.That(ClientCheckRules.BackupLevel(false, null, _Now, 7), Is.EqualTo(ClientCheckLevel.Ok), "non attendue");
            });
        }

        void Version_ShouldProposeAnUpdateOnlyWhenBehind()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientCheckRules.Latest(["1.2.4", null, "5.10.1", "1.3.0"]), Is.EqualTo("5.10.1"));
                Assert.That(ClientCheckRules.Version("1.2.4", "1.3.0") is { UpdateAvailable: true, Level: ClientCheckLevel.Warning }, Is.True);
                Assert.That(ClientCheckRules.Version("1.3.0", "1.3.0") is { UpdateAvailable: false, Level: ClientCheckLevel.Ok }, Is.True);
                Assert.That(ClientCheckRules.Version(null, "1.3.0").Level, Is.EqualTo(ClientCheckLevel.Unknown));
            });
        }

        void Family_ShouldTakeTheFirstFamilyWithAWordInTheName(string name, string? expected) =>
            Assert.That(ClientCheckRules.Family(name, Families), Is.EqualTo(expected));

        void CertificateLevel_WhenCriticalIsAboveWarning_ShouldUseTheWarningThreshold() =>
            Assert.That(ClientCheckRules.CertificateLevel(20, true, null, warningDays: 10, criticalDays: 30), Is.EqualTo(ClientCheckLevel.Ok));

        void DiskLevel_ShouldFollowThresholds(double fraction, ClientCheckLevel expected) =>
            Assert.That(ClientCheckRules.DiskLevel(fraction, 85, 95), Is.EqualTo(expected));

        void RestoreTest_WhenOlderThanTheThreshold_ShouldBeOrange(int days, ClientCheckLevel expected) =>
            Assert.That(ClientCheckRules.RestoreTest([RestoreTask(1, SemaphoreTaskStatus.Success, _Now.AddDays(-days))], _Now, 90).Level, Is.EqualTo(expected));
    }

    private static readonly (int? days, bool? valid, bool? dns, ClientCheckLevel expected)[] CertificateLevel_ShouldFollowThresholdsValidityAndDnsCases =
    [
        (90, true, null, ClientCheckLevel.Ok),
        (30, true, null, ClientCheckLevel.Warning),
        (23, true, true, ClientCheckLevel.Warning),
        (7, true, true, ClientCheckLevel.Critical),
        (-2, true, true, ClientCheckLevel.Critical),
        (90, false, true, ClientCheckLevel.Warning),
        (90, true, false, ClientCheckLevel.Warning),
        (null, null, null, ClientCheckLevel.Unknown),
        (null, null, false, ClientCheckLevel.Warning),
    ];

    private static SemaphoreTaskDto RestoreTask(int id, SemaphoreTaskStatus status, DateTimeOffset end) =>
        new() { Id = id, Status = status, Created = end.AddMinutes(-20), Start = end.AddMinutes(-19), End = end };

    private static readonly (string? left, string? right, int sign)[] CompareVersions_ShouldCompareNumericPartsAsNumbersCases =
    [
        ("1.3.1", "1.2.4", 1),
        ("1.10.0", "1.9.9", 1),
        ("v1.3.0", "1.3.0", 0),
        ("1.3", "1.3.0", 0),
        ("4.4.7", "5.1.2", -1),
        (null, "5.1.2", -1),
        ("1.2.0-rc1", "1.2.0", -1),
        ("1.2.0", "1.2.0-rc1", 1),
        ("1.2.0-rc1", "1.2.0-rc2", -1),
        ("1.2.0-rc.2", "1.2.0-rc.10", -1),
        ("1.2.0-rc1", "1.2.0-rc1", 0),
        ("1.2.0-rc1", "1.2.1", -1),
        ("1.2.0-beta", "1.2.0-beta.1", -1),
        ("1.2.0+abc", "1.2.0", 0),
    ];
}
