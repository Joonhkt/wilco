using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Backups report: a datastore's "verified … ago" and "cleaned … ago", from the last successful run of a PBS job.</summary>
[TestFixture]
public sealed class BackupsReportLastRunTests
{
    private static PbsJob Job(string store, long end, string? state) => new() { Id = $"v-{end}", Store = store, LastRunEndTime = end, LastRunState = state };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LastRun_WhenLatestVerifyFailed_ShouldKeepTheLastSuccessfulOne", LastRun_WhenLatestVerifyFailed_ShouldKeepTheLastSuccessfulOne),
            ("LastRun_WhenEveryRunFailed_ShouldSayNeverVerified", LastRun_WhenEveryRunFailed_ShouldSayNeverVerified),
            ("LastRun_WhenOtherStore_ShouldIgnoreIt", LastRun_WhenOtherStore_ShouldIgnoreIt));

        void LastRun_WhenLatestVerifyFailed_ShouldKeepTheLastSuccessfulOne()
        {
            var jobs = new[] { Job("backups", 1_000, "OK"), Job("backups", 2_000, "verification failed - please check the log for details") };

            Assert.That(BackupsReportService.LastRun(jobs, "backups"), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1_000)));
        }

        void LastRun_WhenEveryRunFailed_ShouldSayNeverVerified() =>
            Assert.That(BackupsReportService.LastRun([Job("backups", 2_000, "error")], "backups"), Is.Null);

        void LastRun_WhenOtherStore_ShouldIgnoreIt() =>
            Assert.That(BackupsReportService.LastRun([Job("archive", 2_000, "OK")], "backups"), Is.Null);
    }
}
