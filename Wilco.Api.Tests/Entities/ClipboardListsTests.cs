using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Lists copied by the Copy button of the audit log and the notification log; number of re-reads of a list.</summary>
[TestFixture]
public sealed class ClipboardListsTests
{
    private static readonly DateTimeOffset _At = new(2026, 10, 3, 8, 30, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AuditEntries_ShouldGiveOneLinePerEntryInTheDisplayedOrder", AuditEntries_ShouldGiveOneLinePerEntryInTheDisplayedOrder),
            ("Notifications_ShouldUseTheDisplayedLabelsAndKeepTheErrorOnOneLine", Notifications_ShouldUseTheDisplayedLabelsAndKeepTheErrorOnOneLine),
            ("RequestSequence_WhenANewReloadStarts_ShouldIgnoreTheOlderResponse", RequestSequence_WhenANewReloadStarts_ShouldIgnoreTheOlderResponse),
            ("AuditEntries_WhenEntryHasAnOperationNumber_ShouldStartWithIt", AuditEntries_WhenEntryHasAnOperationNumber_ShouldStartWithIt),
            ("AuditStatus_WhenTaskStillRunning_ShouldSayInProgress", AuditStatus_WhenTaskStillRunning_ShouldSayInProgress));

        void AuditEntries_ShouldGiveOneLinePerEntryInTheDisplayedOrder()
        {
            AuditEntryDto[] entries =
            [
                new()
                {
                    Timestamp = _At, UserEmail = "alice@example.com", Action = "Start", EntityType = "Vm", EntityId = "5000", EntityName = "web-01",
                    DatacenterName = "Paris", Success = true, CorrelationId = "abc123", Upid = "UPID:pve-node-01:1:2:3:qmstart:5000:x:", TaskStatus = "OK"
                },
                new() { Timestamp = _At.AddMinutes(1), UserEmail = "bob@example.com", Action = "AccessDenied", EntityType = "Security", EntityId = "POST /api/x" }
            ];

            var lines = ClipboardText.AuditEntries(entries).Split('\n');

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Length.EqualTo(2));
                Assert.That(lines[0], Is.EqualTo($"{DisplayFormat.DateTime(_At)} · alice@example.com · Start · Vm · web-01 (5000) · Paris · OK · " +
                                                  "Corrélation : abc123 · UPID:pve-node-01:1:2:3:qmstart:5000:x:"));
                Assert.That(lines[1], Is.EqualTo($"{DisplayFormat.DateTime(_At.AddMinutes(1))} · bob@example.com · AccessDenied · Security · POST /api/x · Erreur"),
                    "champs vides omis");
            });
        }

        void Notifications_ShouldUseTheDisplayedLabelsAndKeepTheErrorOnOneLine()
        {
            NotificationDto[] items =
            [
                new()
                {
                    CreatedAt = _At, Channel = NotificationChannel.Odoo, Recipient = "it@example.com", Subject = "Prolongation refusée", Status = NotificationStatus.Failed,
                    Reference = "42", AuthorName = "Alice", Error = "connexion refusée\r\nnouvel essai"
                }
            ];

            var text = ClipboardText.Notifications(items, c => c == NotificationChannel.Odoo ? "Ticket Odoo" : "?", s => s == NotificationStatus.Failed ? "Échec" : "?");

            Assert.That(text, Is.EqualTo($"{DisplayFormat.DateTime(_At)} · Ticket Odoo · it@example.com · Prolongation refusée · Échec · Référence : 42 · Alice · " +
                                         "Raison : connexion refusée nouvel essai"));
        }

        void RequestSequence_WhenANewReloadStarts_ShouldIgnoreTheOlderResponse()
        {
            var requests = new RequestSequence();

            var first = requests.Next();
            var second = requests.Next();

            Assert.Multiple(() =>
            {
                Assert.That(requests.IsCurrent(first), Is.False, "réponse d'une relecture remplacée");
                Assert.That(requests.IsCurrent(second), Is.True);
                Assert.That(requests.Current, Is.EqualTo(second), "page suivante de la même liste");
            });
        }

        void AuditEntries_WhenEntryHasAnOperationNumber_ShouldStartWithIt()
        {
            var line = ClipboardText.AuditEntries([new AuditEntryDto { Timestamp = _At, UserEmail = "a@b.example", Action = "Reboot", OperationNumber = "11131.26A-42" }]);

            Assert.That(line, Does.StartWith($"11131.26A-42 · {DisplayFormat.DateTime(_At)} · a@b.example"));
        }

        void AuditStatus_WhenTaskStillRunning_ShouldSayInProgress() =>
            Assert.That(ClipboardText.AuditStatus(new AuditEntryDto { Success = true, TaskStatus = "Running" }), Is.EqualTo("En cours"));
    }
}
