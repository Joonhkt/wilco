using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Maintenance and backups: only those that touch the node and run soon are paused.</summary>
[TestFixture]
public sealed class MaintenanceBackupRulesTests
{
    private static readonly TimeZoneInfo _Zone = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 20, 0, 0, TimeSpan.Zero);
    private static readonly (int, string?)[] _OnNode = [(101, null), (102, "compta")];

    private static BackupJobDto Job(string id, string schedule = "21:00", BackupSelection selection = BackupSelection.All, bool enabled = true, string? node = null,
        int[]? vmIds = null, int[]? excluded = null, string? pool = null) =>
        new() { Id = id, Schedule = schedule, Selection = selection, Enabled = enabled, Node = node, VmIds = vmIds ?? [], Excluded = excluded ?? [], Pool = pool };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Soon_WhenJobsMixed_ShouldKeepEnabledOnesTouchingTheNodeSoon", Soon_WhenJobsMixed_ShouldKeepEnabledOnesTouchingTheNodeSoon),
            ("Paused_WhenAMissedRunFellDuringAPause_ShouldBeTrueOnlyInsideIt", Paused_WhenAMissedRunFellDuringAPause_ShouldBeTrueOnlyInsideIt));

        void Soon_WhenJobsMixed_ShouldKeepEnabledOnesTouchingTheNodeSoon()
        {
            var jobs = new[]
            {
                Job("tout"),
                Job("plus-tard", schedule: "sat 03:00"),
                Job("arretee", enabled: false),
                Job("autre-noeud", node: "pve3"),
                Job("ce-noeud", node: "pve2"),
                Job("liste", selection: BackupSelection.VmIds, vmIds: [101]),
                Job("liste-ailleurs", selection: BackupSelection.VmIds, vmIds: [300]),
                Job("pool", selection: BackupSelection.Pool, pool: "compta"),
                Job("tout-exclu", excluded: [101, 102])
            };

            var soon = MaintenanceBackupRules.Soon(jobs, _OnNode, "pve2", _Now, TimeSpan.FromHours(12), _Zone);

            Assert.That(soon.Select(j => j.Id), Is.EqualTo(new[] { "tout", "ce-noeud", "liste", "pool" }));
        }

        void Paused_WhenAMissedRunFellDuringAPause_ShouldBeTrueOnlyInsideIt()
        {
            (string, DateTimeOffset, DateTimeOffset?)[] pauses = [("nuit", _Now, _Now.AddHours(2)), ("jour", _Now, null)];

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceBackupRules.Paused("nuit", _Now.AddHours(1), pauses), Is.True);
                Assert.That(MaintenanceBackupRules.Paused("nuit", _Now.AddHours(3), pauses), Is.False);
                Assert.That(MaintenanceBackupRules.Paused("jour", _Now.AddDays(5), pauses), Is.True, "pas encore reprise");
                Assert.That(MaintenanceBackupRules.Paused("autre", _Now.AddHours(1), pauses), Is.False);
            });
        }
    }
}
