using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Planned deletion of a snapshot: at the scheduled time, it only targets the snapshot of the same life of the VM; number reused by
///     another VM or snapshot with the same name taken afterwards: never deleted.
/// </summary>
[TestFixture]
public sealed class SnapshotExpiryServiceTests
{
    private static readonly DateTimeOffset _Planned = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Margin = TimeSpan.FromSeconds(60);

    private IGuestOperationsService _Guests = null!;
    private SnapshotExpiryService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Guests = Substitute.For<IGuestOperationsService>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds).Returns(60L);
        _Service = new SnapshotExpiryService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), _Guests, Substitute.For<IInventoryService>(),
            Substitute.For<ITaskTracker>(), Substitute.For<IArmingService>(), Substitute.For<IAccessResolver>(), Substitute.For<IAuditService>(),
            TimeProvider.System, NullLogger<SnapshotExpiryService>.Instance, new ScheduleSeals(Substitute.For<IEncryptionService>()), settings);
    }

    [Test]
    public async Task TargetAsync_WhenTheSameVmLife_ShouldDeleteTheSnapshot()
    {
        Guest(new GuestCreation(_Planned.AddDays(-30), null), ("avant-maj", _Planned.AddSeconds(-20)));

        Assert.That(await _Service.TargetAsync(Row(), CancellationToken.None), Is.EqualTo(SnapshotExpiryTarget.Same));
    }

    [Test]
    public async Task TargetAsync_WhenTheVmIsGone_ShouldSkipIt()
    {
        _Guests.GetCreationAsync("dc1", 141055, Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.NotFound("VM 141055 introuvable"));

        Assert.That(await _Service.TargetAsync(Row(), CancellationToken.None), Is.EqualTo(SnapshotExpiryTarget.GuestGone));
    }

    [Test]
    public async Task TargetAsync_WhenTheVmNumberIsReused_ShouldNeverDeleteTheNewSnapshot()
    {
        // VM deleted then number reused (birth certainly after the line), snapshot with the same name taken outside wilco.
        Guest(new GuestCreation(_Planned.AddHours(3), null), ("avant-maj", _Planned.AddHours(4)));

        Assert.That(await _Service.TargetAsync(Row(), CancellationToken.None), Is.EqualTo(SnapshotExpiryTarget.EarlierGuest));
    }

    [Test]
    public async Task TargetAsync_WhenTheVmNumberIsReusedWithoutABirthTrace_ShouldKeepTheLaterSnapshot()
    {
        // History rotated, VM cloned outside wilco (ctime of the template): only the snapshot time says it is not that of the line.
        Guest(new GuestCreation(null, _Planned.AddDays(-200)), ("avant-maj", _Planned.AddHours(4)));

        Assert.That(await _Service.TargetAsync(Row(), CancellationToken.None), Is.EqualTo(SnapshotExpiryTarget.LaterSnapshot));
    }

    [Test]
    public async Task TargetAsync_WhenWilcoTookTheSnapshotOnTheSameLife_ShouldDeleteItAsToday()
    {
        // "Delete after": the line is written just after the send, Proxmox dates the snapshot a few seconds later.
        Guest(new GuestCreation(null, null), ("avant-maj", _Planned.AddSeconds(5)));

        Assert.That(await _Service.TargetAsync(Row(), CancellationToken.None), Is.EqualTo(SnapshotExpiryTarget.Same));
    }

    [Test]
    public async Task TargetAsync_WhenTheSnapshotIsGone_ShouldSkipIt()
    {
        Guest(new GuestCreation(_Planned.AddDays(-30), null), ("autre", _Planned.AddSeconds(-20)));

        Assert.That(await _Service.TargetAsync(Row(), CancellationToken.None), Is.EqualTo(SnapshotExpiryTarget.SnapshotGone));
    }

    [Test]
    public void Target_WhenAPlannedDeletion_ShouldOnlyAimAtTheSnapshotOfTheSameLife()
    {
        var before = new GuestCreation(_Planned.AddDays(-1), _Planned.AddDays(-1));
        Assert.Multiple(() =>
        {
            Assert.That(SnapshotExpiryRules.Target(_Planned, before, true, _Planned.AddSeconds(-1), _Margin), Is.EqualTo(SnapshotExpiryTarget.Same));
            Assert.That(SnapshotExpiryRules.Target(_Planned, before, true, null, _Margin), Is.EqualTo(SnapshotExpiryTarget.Same));
            Assert.That(SnapshotExpiryRules.Target(_Planned, null, true, _Planned, _Margin), Is.EqualTo(SnapshotExpiryTarget.Same));
            Assert.That(SnapshotExpiryRules.Target(_Planned, before, true, _Planned.AddSeconds(59), _Margin), Is.EqualTo(SnapshotExpiryTarget.Same));
            Assert.That(SnapshotExpiryRules.Target(_Planned, before, true, _Planned.AddSeconds(61), _Margin), Is.EqualTo(SnapshotExpiryTarget.LaterSnapshot));
            Assert.That(SnapshotExpiryRules.Target(_Planned, before, false, null, _Margin), Is.EqualTo(SnapshotExpiryTarget.SnapshotGone));
            // Birth certainly after the line, or "meta: ctime" beyond the margin: another VM with the same number.
            Assert.That(SnapshotExpiryRules.Target(_Planned, new GuestCreation(_Planned.AddSeconds(1), null), true, _Planned.AddDays(-1), _Margin),
                Is.EqualTo(SnapshotExpiryTarget.EarlierGuest));
            Assert.That(SnapshotExpiryRules.Target(_Planned, new GuestCreation(null, _Planned.AddMinutes(2)), false, null, _Margin),
                Is.EqualTo(SnapshotExpiryTarget.EarlierGuest));
            Assert.That(SnapshotExpiryRules.Target(_Planned, new GuestCreation(null, _Planned.AddSeconds(30)), true, _Planned, _Margin),
                Is.EqualTo(SnapshotExpiryTarget.Same));
        });
    }

    private void Guest(GuestCreation creation, params (string Name, DateTimeOffset Created)[] snapshots)
    {
        _Guests.GetCreationAsync("dc1", 141055, Arg.Any<CancellationToken>()).Returns(creation);
        _Guests.GetSnapshotsAsync("dc1", 141055, Arg.Any<CancellationToken>())
            .Returns([.. snapshots.Select(s => new SnapshotDto { Name = s.Name, Created = s.Created })]);
    }

    private static SnapshotExpiryRow Row() => new()
    {
        Id = 7, DatacenterId = "dc1", VmId = 141055, VmName = "f2-vm-a", JobId = "snap-1", Snapshot = "avant-maj", Mode = SnapshotAutoDelete.Day,
        DueAt = _Planned.AddDays(1), State = SnapshotAutoState.Running, CreatedAt = _Planned, UserId = "u1", UserEmail = "u1@test", UserRolesJson = "[]",
        AccessJson = "{}"
    };

    [Test]
    public void CreationSnapshotEnEchecAnnuleLePlanDExpiration()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SnapshotExpiryRules.CreationFailed(TaskState.Error), Is.True);
            Assert.That(SnapshotExpiryRules.CreationFailed(TaskState.Ok), Is.False);
            Assert.That(SnapshotExpiryRules.CreationFailed(TaskState.Warning), Is.False);
        });
    }
}
