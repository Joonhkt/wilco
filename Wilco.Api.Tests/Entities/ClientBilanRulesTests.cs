using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientBilanRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    private static ClientDetailDto Detail(params ClientAlertDto[] alerts) => new()
    {
        Client = new ClientDto { Code = "delta", Name = "Delta SA", DatacenterId = "dc1", Pool = "delta", AppVersion = "2.11.0" },
        Datacenter = new DatacenterRef("dc1", "Clients", DatacenterProtection.Production),
        Vms = [new ClientVmDto { VmId = 100, Name = "delta-web", Status = "running" }],
        Alerts = alerts
    };

    private static ClientHistoryEntryDto Entry(int daysAgo, bool? success) => new() { At = _Now.AddDays(-daysAgo), Title = "x", Success = success };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Text_WhenNothingIsWrong_ShouldWriteEverySectionAndNothingToReport", Text_WhenNothingIsWrong_ShouldWriteEverySectionAndNothingToReport),
            ("Build_WhenChecksArePending_ShouldFallBackOnTheRegistryVersionAndVmBackups", Build_WhenChecksArePending_ShouldFallBackOnTheRegistryVersionAndVmBackups),
            ("Build_WhenHistoryHasOldAndRecentEntries_ShouldCountOnlyTheLast30Days", Build_WhenHistoryHasOldAndRecentEntries_ShouldCountOnlyTheLast30Days),
            ("Build_WhenAnOperationFailed_ShouldListItAsAnIssueSoNothingIsNotToReport", Build_WhenAnOperationFailed_ShouldListItAsAnIssueSoNothingIsNotToReport),
            ("Build_WhenHistoryIsNotRead_ShouldLeaveOperationsUnknown", Build_WhenHistoryIsNotRead_ShouldLeaveOperationsUnknown),
            ("Build_WhenAlertsExist_ShouldListThemAsIssues", Build_WhenAlertsExist_ShouldListThemAsIssues),
            ("Version_WhenAnUpdateIsAvailable_ShouldNameTheLatest", Version_WhenAnUpdateIsAvailable_ShouldNameTheLatest));

        void Text_WhenNothingIsWrong_ShouldWriteEverySectionAndNothingToReport()
        {
            var checks = new ClientChecksDto
            {
                Code = "delta",
                Availability = [new ClientServiceAvailabilityDto { Name = "Web", Percent = 0.9987 }],
                Version = new ClientVersionDto { Installed = "2.11.0", Latest = "2.11.0" }
            };

            var text = ClientBilanRules.Text(ClientBilanRules.Build(Detail(), checks, new ClientHistoryDto { Entries = [Entry(3, true)] }, _Now));

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("Bilan de Delta SA (delta) au 01/11/2026"));
                Assert.That(text, Does.Contain("- Web : 99,9"));
                Assert.That(text, Does.Contain("- delta-web : aucune"));
                Assert.That(text, Does.Contain("- Test de restauration : jamais fait"));
                Assert.That(text, Does.Contain("- 2.11.0 (à jour)"));
                Assert.That(text, Does.Contain("- 1 réussies"));
                Assert.That(text, Does.EndWith("- rien à signaler"));
            });
        }

        void Build_WhenChecksArePending_ShouldFallBackOnTheRegistryVersionAndVmBackups()
        {
            var detail = Detail();
            var bilan = ClientBilanRules.Build(detail, new ClientChecksDto { Code = "delta", Pending = true }, null, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(bilan.Installed, Is.EqualTo("2.11.0"));
                Assert.That(bilan.Services, Is.Empty);
                Assert.That(bilan.Backups.Select(b => b.Vm), Is.EqualTo(new[] { "delta-web" }));
            });
        }

        void Build_WhenHistoryHasOldAndRecentEntries_ShouldCountOnlyTheLast30Days()
        {
            var history = new ClientHistoryDto { Entries = [Entry(2, true), Entry(5, true), Entry(9, false), Entry(40, true), Entry(1, null)] };

            var bilan = ClientBilanRules.Build(Detail(), null, history, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(bilan.OperationsDone, Is.EqualTo(2));
                Assert.That(bilan.OperationsFailed, Is.EqualTo(1));
            });
        }

        void Build_WhenAnOperationFailed_ShouldListItAsAnIssueSoNothingIsNotToReport()
        {
            var history = new ClientHistoryDto { Entries = [Entry(2, true), Entry(9, false)] };
            var failedOnly = ClientBilanRules.Build(Detail(), null, history, _Now);
            var allGood = ClientBilanRules.Build(Detail(), null, new ClientHistoryDto { Entries = [Entry(2, true)] }, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(failedOnly.Issues, Has.Count.EqualTo(1));
                Assert.That(ClientBilanRules.Text(failedOnly), Does.Not.Contain("rien à signaler"));
                Assert.That(allGood.Issues, Is.Empty);
            });
        }

        void Build_WhenHistoryIsNotRead_ShouldLeaveOperationsUnknown()
        {
            var bilan = ClientBilanRules.Build(Detail(), null, null, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(bilan.OperationsDone, Is.Null);
                Assert.That(ClientBilanRules.Operations(bilan), Is.EqualTo("non lues"));
            });
        }

        void Build_WhenAlertsExist_ShouldListThemAsIssues()
        {
            var alert = new ClientAlertDto { Kind = ClientAlertKind.BackupOld, Subject = "delta-web", Message = "sauvegarde de plus de 7 jours" };

            var bilan = ClientBilanRules.Build(Detail(alert), null, null, _Now);

            Assert.That(bilan.Issues, Is.EqualTo(new[] { "delta-web : sauvegarde de plus de 7 jours" }));
        }

        void Version_WhenAnUpdateIsAvailable_ShouldNameTheLatest()
        {
            var bilan = new ClientBilan { Name = "n", Code = "c", Installed = "2.0.0", Latest = "2.11.0", UpdateAvailable = true };

            Assert.That(ClientBilanRules.Version(bilan), Is.EqualTo("2.0.0, la 2.11.0 est disponible"));
        }
    }
}
