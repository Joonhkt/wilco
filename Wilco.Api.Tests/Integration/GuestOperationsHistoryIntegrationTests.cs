using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>VM page › Operations: only those of the VM since its creation, never those of an old VM with the same number.</summary>
[TestFixture]
public sealed class GuestOperationsHistoryIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    // One API per class: database reset and fake Proxmox rebuilt before each test, without restart.
    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task GetGuestOperations_WhenAnOldVmWithTheSameIdWasDeleted_ShouldListOnlyTheNewOne()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        var now = DateTimeOffset.UtcNow;
        await audit.InsertAsync(Entry(AuditActions.Start, now.AddDays(-3), "26A-1"), CancellationToken.None);
        await audit.InsertAsync(Entry(AuditActions.Destroy, now.AddDays(-2), "26A-2"), CancellationToken.None);
        await audit.InsertAsync(Entry(AuditActions.Destroy, now.AddDays(-2), "26A-3", success: false), CancellationToken.None);
        await audit.InsertAsync(Entry(AuditActions.Reboot, now.AddDays(-1), "26A-4"), CancellationToken.None);
        await audit.InsertAsync(Entry(AuditActions.Shutdown, now, "26A-5"), CancellationToken.None);

        var all = await audit.GetGuestOperationsAsync("dc1", 104, 50, null, CancellationToken.None);
        var sinceCreation = await audit.GetGuestOperationsAsync("dc1", 104, 50, now.AddHours(-1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(all.Select(e => e.OperationNumber), Is.EqualTo(new[] { "26A-5", "26A-4", "26A-3" }),
                "après la dernière suppression réussie : ni l'ancienne VM, ni sa suppression");
            Assert.That(sinceCreation.Select(e => e.OperationNumber), Is.EqualTo(new[] { "26A-5" }), "depuis la date de création de la VM");
        });
    }

    private static AuditRecord Entry(string action, DateTimeOffset at, string number, bool success = true) => new()
    {
        Timestamp = at, UserId = "user:am", UserEmail = "am@example.com", Action = action, EntityType = AuditEntityTypes.VirtualMachine,
        EntityId = "104", EntityName = "compta2", DatacenterId = "dc1", DatacenterName = "Paris", Success = success, OperationNumber = number
    };
}
