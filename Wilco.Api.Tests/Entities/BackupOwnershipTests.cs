using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Backup coverage: only a copy of its own, readable and not corrupted, protects a VM; "failed" does not depend on the order.</summary>
[TestFixture]
public sealed class BackupOwnershipTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Vm(string dc, string name = "web", int id = 100) => new()
    {
        DatacenterId = dc, DatacenterName = dc, VmId = id, Name = name, Node = "pve1", Status = "running", Type = GuestType.Qemu
    };

    private static BackupPlannerJobDto Job(string id, BackupSelection selection, string dc = "dc1", params int[] vms) => new()
    {
        DatacenterId = dc, Job = new BackupJobDto { Id = id, Enabled = true, Schedule = "daily", Storage = "pbs", Selection = selection, VmIds = vms }
    };

    private static BackupRunDto Run(string job, DateTimeOffset at, bool ok, string dc = "dc1") => new()
    {
        DatacenterId = dc, JobId = job, ScheduledAt = at, Start = at, End = at.AddMinutes(10), Ok = ok, Status = ok ? "OK" : "job errors"
    };

    private static BackupsReportDto Build(IReadOnlyList<GuestSummary> guests, IReadOnlyList<BackupCopyDto> copies, IReadOnlyList<BackupPlannerJobDto> jobs,
        IReadOnlyList<BackupRunDto> runs) => BackupsReportRules.Build(new BackupsReportInput
    {
        ReadAt = _Now, Datacenters = [.. guests.Select(g => g.DatacenterId).Distinct().Select(d => new ReportPlaceDto(d, d, false))], Guests = guests,
        Copies = copies, Jobs = jobs, Runs = runs
    }, _Now, TimeZoneInfo.Utc, 24, 5, 14);

    [Test]
    public void Protection_WhenSecondCoveringJobFailedAfterLastCopy_ShouldCountFailedWhateverTheJobOrder()
    {
        BackupCopyDto[] copies = [new("dc1", 100, _Now.AddHours(-3), 1000, "pbs")];
        // Weekly "all VMs" succeeded 3 h ago; nightly (list) failed 1 h ago, after the last copy.
        BackupRunDto[] runs = [Run("weekly", _Now.AddHours(-3), true), Run("nightly", _Now.AddHours(-1), false)];
        var nightlyFirst = Build([Vm("dc1")], copies, [Job("nightly", BackupSelection.VmIds, "dc1", 100), Job("weekly", BackupSelection.All)], runs);
        var weeklyFirst = Build([Vm("dc1")], copies, [Job("weekly", BackupSelection.All), Job("nightly", BackupSelection.VmIds, "dc1", 100)], runs);

        Assert.Multiple(() =>
        {
            Assert.That(weeklyFirst.Failed, Is.EqualTo(1), "échec de la nocturne caché derrière l'hebdomadaire");
            Assert.That(nightlyFirst.Failed, Is.EqualTo(1));
        });
    }

    [Test]
    public void Flatten_WhenThePbsVerificationOfACopyFailed_ShouldNotKeepIt()
    {
        PveStorageContent Copy(string state) => new()
        {
            VolId = $"pbs:backup/vm/100/{state}", CTime = _Now.AddHours(-3).ToUnixTimeSeconds(), Size = 1000, Format = "pbs-vm", VmId = 100,
            Verification = JsonDocument.Parse($"{{\"state\":\"{state}\",\"upid\":\"x\"}}").RootElement
        };

        var entries = BackupInventoryRules.Flatten(["pbs"], [[Copy("failed"), Copy("ok")]]);

        Assert.That(entries.Select(e => e.VolId), Is.EqualTo(new[] { "pbs:backup/vm/100/ok" }), "copie corrompue comptée comme protection");
    }

    [Test]
    public void Build_WhenAnotherDatacenterSameNumberWroteTheOnlyArchiveOfASharedStorage_ShouldNotCountItProtected()
    {
        const string File = "nas:dump/vzdump-qemu-100-2026_11_25-22_00_00.vma.zst";
        var at = _Now.AddHours(-14);
        // Same NAS declared by A and B: the archive written by B for ITS VM 100 (note "db") is read from both sides.
        BackupCopyDto[] copies = [new("dcA", 100, at, 1000, "nas", File, "db"), new("dcB", 100, at, 1000, "nas", File, "db")];

        var report = Build([Vm("dcA", "web"), Vm("dcB", "db")], copies, [Job("j", BackupSelection.All, "dcA"), Job("j", BackupSelection.All, "dcB")], []);

        Assert.Multiple(() =>
        {
            Assert.That(report.Guests, Is.EqualTo(2));
            Assert.That(report.Protected, Is.EqualTo(1), "seule la VM de B, désignée par la note, est protégée");
        });
    }

    [Test]
    public void Owned_WhenASharedArchiveCannotBeAttributed_ShouldCountItForEachDatacenterMarkedUncertain()
    {
        var at = _Now.AddHours(-14);
        BackupCopyDto[] copies =
        [
            new("dcA", 100, at, 1000, "nas", "nas:dump/a.vma.zst"), new("dcB", 100, at, 1000, "nas", "nas:dump/a.vma.zst"),
            new("dcA", 101, at, 1000, "local", "local:dump/b.vma.zst")
        ];

        var owned = BackupProtectionRules.Owned(copies, (_, _) => "web");

        // Old assertion (archive removed from both datacenters) = defect V3A-3: the real VM was reported "without backup".
        Assert.That(owned.Select(c => (c.DatacenterId, c.VmId, c.UncertainOwner)),
            Is.EqualTo(new[] { ("dcA", 100, true), ("dcB", 100, true), ("dcA", 101, false) }), "archive partagée sans note : comptée, propriétaire incertain");
    }
}
