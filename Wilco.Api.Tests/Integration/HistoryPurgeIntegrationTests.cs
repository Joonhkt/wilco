using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     History purge on PostgreSQL: each table loses its rows older than its default retention, never
///     a row still useful (evacuation not returned, pending request, test not cleaned up, last report mail).
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.All)]
public sealed class HistoryPurgeIntegrationTests
{
    [Test]
    public async Task PurgeAsync_WhenRowsAreOlderThanTheirRetention_ShouldEraseThemAndKeepTheUsefulOnes()
    {
        await using var factory = new ApiFactory();
        var now = DateTimeOffset.UtcNow;
        await using (var db = await DbAsync(factory))
        {
            db.Notifications.AddRange(Notification("vieux", now.AddDays(-91)), Notification("recent", now.AddDays(-89)));
            db.Evacuations.AddRange(Evacuation(101, now.AddDays(-200), now.AddDays(-91)), Evacuation(102, now.AddDays(-200), now.AddDays(-89)),
                Evacuation(103, now.AddDays(-200), null));
            db.PbsRestoreTests.AddRange(RestoreTest("t-vieux", now.AddDays(-400), true, PbsRestoreTestStatus.Ok),
                RestoreTest("t-sale", now.AddDays(-400), false, PbsRestoreTestStatus.Failed), RestoreTest("t-recent", now.AddDays(-300), true, PbsRestoreTestStatus.Ok));
            db.TokenArmingRequests.AddRange(Arming("a-vieux", TokenArmingState.Refused, now.AddDays(-91), null),
                Arming("a-accord", TokenArmingState.Granted, now.AddDays(-91), now.AddDays(-80)), Arming("a-attente", TokenArmingState.Pending, now.AddDays(-91), null));
            db.ReportMailSends.AddRange(Mail("2025-01-01T08", now.AddDays(-500), ReportMailOutcome.Sent), Mail("2025-01-02T08", now.AddDays(-499), ReportMailOutcome.Sent),
                Mail("2025-01-03T08", now.AddDays(-498), "échec"));
            await db.SaveChangesAsync();
        }

        await factory.Services.GetRequiredService<HistoryPurge>().PurgeAsync(CancellationToken.None);

        await using (var db = await DbAsync(factory))
        {
            var notifications = await db.Notifications.Select(n => n.Subject).ToListAsync();
            var evacuations = await db.Evacuations.Select(e => e.VmId).OrderBy(v => v).ToListAsync();
            var tests = await db.PbsRestoreTests.Select(t => t.Id).OrderBy(t => t).ToListAsync();
            var armings = await db.TokenArmingRequests.Select(r => r.TokenName).OrderBy(t => t).ToListAsync();
            var mails = await db.ReportMailSends.Select(m => m.Slot).OrderBy(s => s).ToListAsync();
            Assert.Multiple(() =>
            {
                Assert.That(notifications, Is.EqualTo(new[] { "recent" }));
                Assert.That(evacuations, Is.EqualTo(new[] { 102, 103 }), "une VM pas revenue reste");
                Assert.That(tests, Is.EqualTo(new[] { "t-recent", "t-sale" }), "un test pas nettoyé reste");
                Assert.That(armings, Is.EqualTo(new[] { "a-accord", "a-attente" }), "accord fini il y a 80 jours, demande en attente : gardés");
                Assert.That(mails, Is.EqualTo(new[] { "2025-01-02T08", "2025-01-03T08" }), "dernier envoi et dernier envoi réussi gardés");
            });
        }
    }

    private static NotificationRow Notification(string subject, DateTimeOffset at) =>
        new() { CreatedAt = at, Channel = NotificationChannel.Email, Recipient = "it@x", Subject = subject, Status = NotificationStatus.Sent };

    private static EvacuationRow Evacuation(int vmId, DateTimeOffset at, DateTimeOffset? returned) =>
        new() { DatacenterId = "dc", SourceNode = "pve1", VmId = vmId, TargetNode = "pve2", CreatedAt = at, CreatedBy = "admin", ReturnedAt = returned };

    private static PbsRestoreTestRow RestoreTest(string id, DateTimeOffset at, bool cleaned, PbsRestoreTestStatus status) =>
        new()
        {
            Id = id, DatacenterId = "dc", DatacenterName = "DC", ServerId = "pbs", Store = "s", Namespace = "", BackupType = "vm", BackupId = "100",
            BackupTime = at, TempVmId = 9000, TempName = "wilco-test", Node = "pve1", StartedAt = at, FinishedAt = at, Status = status, Cleaned = cleaned,
            By = "admin"
        };

    private static TokenArmingRequestRow Arming(string token, TokenArmingState state, DateTimeOffset expires, DateTimeOffset? grantedUntil) =>
        new()
        {
            TokenId = 1, TokenName = token, OwnerId = "o", OwnerLogin = "o", DatacenterId = "dc", DatacenterName = "DC", Gestures = "start", VmIds = "100",
            VmNames = "vm", State = state, CreatedAt = expires.AddMinutes(-30), ExpiresAt = expires, GrantedUntil = grantedUntil
        };

    private static ReportMailSendRow Mail(string slot, DateTimeOffset at, string outcome) => new() { Slot = slot, SentAt = at, Outcome = outcome };

    private static Task<WilcoDbContext> DbAsync(ApiFactory factory) =>
        factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
}
