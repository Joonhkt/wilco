using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Backup runs of the report mail: same outcome as the Backups report, warnings included.</summary>
[TestFixture]
public sealed class ReportDataCollectorTests
{
    private static readonly DateTimeOffset _At = new(2026, 10, 19, 2, 0, 0, TimeSpan.Zero);
    private static readonly DatacenterRecord _Datacenter = new() { Id = "dc1", Name = "Paris", ApiUrl = "", TokenId = "", TokenSecret = "" };

    private static BackupRunDto Run(bool ok, string? status, bool missed = false) => new()
    {
        DatacenterId = "dc1", JobId = "job-1", ScheduledAt = _At, Start = _At, End = _At.AddMinutes(5), Ok = ok, Status = status, Missed = missed
    };

    private static IReadOnlyList<ReportRunData> Map(BackupRunDto run, Dictionary<string, string>? stored = null) =>
        ReportDataCollector.MapRuns(new BackupPlannerDto { Runs = [run] }, [_Datacenter], _At.AddDays(-30), stored ?? []);

    [Test]
    public void Backups_WhenWarningsWithoutStoredResult_ShouldBeWarning() =>
        Assert.That(Map(Run(false, "WARNINGS: 1")).Single().Result, Is.EqualTo(ReportRunResult.Warning));

    [Test]
    public void Backups_WhenNoStoredResult_ShouldFollowTheRunState()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Map(Run(true, null)).Single().Result, Is.EqualTo(ReportRunResult.Ok));
            Assert.That(Map(Run(false, "job errors")).Single().Result, Is.EqualTo(ReportRunResult.Failed));
            Assert.That(Map(Run(false, null, missed: true) with { End = null }).Single().Result, Is.EqualTo(ReportRunResult.Missed));
        });
    }

    [Test]
    public void Backups_WhenResultIsStored_ShouldUseIt() =>
        Assert.That(Map(Run(false, "job errors"), new Dictionary<string, string> { [$"dc1/job-1/{_At.ToUnixTimeSeconds()}"] = "Warning" }).Single().Result,
            Is.EqualTo(ReportRunResult.Warning));
}
