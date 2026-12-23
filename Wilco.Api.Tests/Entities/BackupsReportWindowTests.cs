using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports › Backups: the "Runs" tile counts the same days as the grid.</summary>
[TestFixture]
public sealed class BackupsReportWindowTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static BackupRunDto Run(DateTimeOffset at) => new()
    {
        DatacenterId = "paris", JobId = "job", ScheduledAt = at, Start = at, End = at.AddMinutes(30), Ok = true,
        Tasks = [new BackupRunTaskDto("pve1", $"UPID:pve1:{at.ToUnixTimeSeconds():X8}:vzdump", at)]
    };

    [Test]
    public void Build_WhenRunOlderThanFirstGridDay_ShouldNotCountInRunsTotal()
    {
        var input = new BackupsReportInput
        {
            ReadAt = _Now, Datacenters = [new ReportPlaceDto("paris", "Paris", false)],
            Jobs = [new BackupPlannerJobDto { DatacenterId = "paris", Job = new BackupJobDto { Id = "job", Selection = BackupSelection.All, Storage = "pbs", Schedule = "21:00" } }],
            Runs = [Run(_Now.AddDays(-6).AddHours(-14)), Run(_Now.AddDays(-1))]
        };

        var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 30);

        Assert.Multiple(() =>
        {
            Assert.That(report.Days[0], Is.EqualTo(new DateOnly(2026, 10, 13)));
            Assert.That(report.RunsTotal, Is.EqualTo(1), "le passage du 12/10 à 22 h est avant le premier jour du damier");
            Assert.That(report.RunsOk, Is.EqualTo(1));
        });
    }
}
