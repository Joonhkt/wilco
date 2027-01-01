using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Snapshot of a production deleted by itself: approved with the operation that took it, it opens its own deletion and nothing else.</summary>
[TestFixture]
[Category("Integration")]
public sealed class SnapshotExpiryArmingIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private static readonly AppUser _Alice = new("alice", "alice@x", [UserRoles.DevOps], null, null);

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task RunDue_WhenItsTimeComes_ShouldDeleteOnlyWhatWasApproved(bool passkeys, bool changed)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var services = factory.Services;
        var id = (await ApiFactory.CreateDatacenterAsync(client)).Id;
        var inventory = services.GetRequiredService<IInventoryService>();
        var production = await inventory.GetDatacenterAsync(id, CancellationToken.None);
        var vmId = (await inventory.GetGuestsAsync(production, CancellationToken.None)).First(g => g is { Type: GuestType.Qemu, IsTemplate: false }).VmId;
        var arming = services.GetRequiredService<IArmingService>();
        var guests = services.GetRequiredService<IGuestOperationsService>();
        var tracker = services.GetRequiredService<ITaskTracker>();
        foreach (var name in new[] { "avant-un", "avant-deux" })
        {
            arming.Arm("alice", production);
            var taken = await guests.CreateSnapshotAsync(id, vmId, new SnapshotCreateRequest { Name = name }, _Alice, CancellationToken.None);
            await tracker.WaitAsync(taken.Upid!, CancellationToken.None);
        }

        await Service(services, TimeProvider.System).PlanSnapshotAsync(id, vmId, "avant-un", SnapshotAutoDelete.Hour, null, _Alice, new AccessInputs("alice", "alice@x", [], []),
            CancellationToken.None);
        arming.Disarm("alice", production);
        var contexts = services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        if (changed)
        {
            // The other snapshot, written directly in the database.
            await using var db = await contexts.CreateDbContextAsync();
            await db.SnapshotExpiries.Where(s => s.DatacenterId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Snapshot, "avant-deux"));
        }

        if (passkeys)
            await ProductionPasskeyTestSetup.SetAsync(services, true);
        try
        {
            await Service(services, new Later()).RunDueAsync(CancellationToken.None);
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(services, false);
        }

        var left = (await guests.GetSnapshotsAsync(id, vmId, CancellationToken.None)).Select(s => s.Name).ToList();
        SnapshotExpiryRow row;
        await using (var db = await contexts.CreateDbContextAsync())
            row = await db.SnapshotExpiries.AsNoTracking().SingleAsync(s => s.DatacenterId == id);
        Assert.Multiple(() =>
        {
            Assert.That(left, Does.Contain("avant-deux"));
            Assert.That(left.Contains("avant-un"), Is.EqualTo(changed), row.Detail);
            Assert.That((row.State, row.Detail), Is.EqualTo(changed ? (SnapshotAutoState.Kept, Messages.Packages_Auto_NotApproved) : (SnapshotAutoState.Done, (string?)null)));
            Assert.That(arming.IsArmed("alice", production), Is.False);
        });
    }

    /// <summary>Real service, for a person who may delete snapshots.</summary>
    private static SnapshotExpiryService Service(IServiceProvider services, TimeProvider time)
    {
        var resolver = Substitute.For<IAccessResolver>();
        resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new EffectiveAccessDto { PrincipalId = "x", Grants = [new AccessGrant(Capabilities.VmSnapshotsDelete, ScopeType.All, null, null)] });
        return ActivatorUtilities.CreateInstance<SnapshotExpiryService>(services, resolver, time);
    }

    private sealed class Later : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddHours(2);
    }
}
