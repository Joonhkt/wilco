using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Log reads specific to a VM or a client: only VM or container type entries count for a number, and the returned
///     entry carries all its fields (guard of the shared reads of <see cref="AuditRepository" />).
/// </summary>
[TestFixture]
public sealed class AuditGuestQueriesIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private IAuditRepository Audit => _Factory.Services.GetRequiredService<IAuditRepository>();

    [Test]
    public async Task GetGuestOperations_WhenAnEntryIsRead_ShouldCarryEveryFieldOfTheRow()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        await Audit.InsertAsync(Full(AuditEntityTypes.VirtualMachine, "104", at), CancellationToken.None);

        var entry = (await Audit.GetGuestOperationsAsync("dc1", 104, 50, null, CancellationToken.None)).Single();

        AssertFull(entry, AuditEntityTypes.VirtualMachine, "104", at);
    }

    [Test]
    public async Task GetClientHistory_WhenAnEntryIsRead_ShouldCarryEveryFieldOfTheRow()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        await Audit.InsertAsync(Full(AuditEntityTypes.Container, "105", at), CancellationToken.None);

        var entry = (await Audit.GetClientHistoryAsync("ACME", "dc1", [105], 50, CancellationToken.None)).Single();

        AssertFull(entry, AuditEntityTypes.Container, "105", at);
    }

    [Test]
    public async Task GetClientHistory_WhenOtherEntriesShareTheNumber_ShouldKeepTheClientItsGuestsAndItsRefusals()
    {
        var now = DateTimeOffset.UtcNow;
        await Audit.InsertAsync(Row(AuditEntityTypes.Client, "ACME", AuditActions.Start, now.AddMinutes(-9), "26A-1", null), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.Security, "client:ACME", AuditActions.Start, now.AddMinutes(-8), "26A-2", null), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.Security, "client:ACME/105", AuditActions.Start, now.AddMinutes(-7), "26A-3", null), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.Container, "105", AuditActions.Start, now.AddMinutes(-6), "26A-4"), CancellationToken.None);
        // Outside the client: another client, a refusal of a code that starts the same, a VM of another datacenter, a node with the same number.
        await Audit.InsertAsync(Row(AuditEntityTypes.Client, "ACME2", AuditActions.Start, now.AddMinutes(-5), "26A-5", null), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.Security, "client:ACME2/105", AuditActions.Start, now.AddMinutes(-4), "26A-6", null), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.VirtualMachine, "105", AuditActions.Start, now.AddMinutes(-3), "26A-7", "dc2"), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.Node, "105", AuditActions.Start, now.AddMinutes(-2), "26A-8"), CancellationToken.None);

        var history = await Audit.GetClientHistoryAsync("ACME", "dc1", [105], 50, CancellationToken.None);

        Assert.That(history.Select(e => e.OperationNumber), Is.EqualTo(new[] { "26A-4", "26A-3", "26A-2", "26A-1" }));
    }

    [Test]
    public async Task GuestReads_WhenANodeEntryHasTheSameNumber_ShouldIgnoreIt()
    {
        var now = DateTimeOffset.UtcNow;
        await Audit.InsertAsync(Row(AuditEntityTypes.VirtualMachine, "104", AuditActions.Start, now.AddMinutes(-9), "26A-1"), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.Node, "104", AuditActions.Destroy, now.AddMinutes(-8), "26A-2"), CancellationToken.None);
        await Audit.InsertAsync(Row(AuditEntityTypes.Node, "104", AuditActions.Reboot, now.AddMinutes(-7), "26A-3"), CancellationToken.None);

        var deletion = await Audit.GetGuestDeletionAsync("dc1", 104, CancellationToken.None);
        var deletions = await Audit.GetGuestDeletionsAsync("dc1", [104], CancellationToken.None);
        var journal = await Audit.GetGuestLifeJournalAsync("dc1", 104, 50, CancellationToken.None);
        var operations = await Audit.GetGuestOperationsAsync("dc1", 104, 50, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(deletion, Is.Null, "la suppression d'un nœud « 104 » n'est pas celle de la VM 104");
            Assert.That(deletions, Is.Empty);
            Assert.That(journal.Select(e => e.OperationNumber), Is.EqualTo(new[] { "26A-1" }));
            Assert.That(operations.Select(e => e.OperationNumber), Is.EqualTo(new[] { "26A-1" }), "la suppression du nœud ne coupe pas l'historique");
        });
    }

    [Test]
    public async Task GetGuestDeletion_WhenTheContainerWasDestroyed_ShouldNameIt()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        await Audit.InsertAsync(Row(AuditEntityTypes.Container, "104", AuditActions.Destroy, at, "26A-1"), CancellationToken.None);

        var deletion = await Audit.GetGuestDeletionAsync("dc1", 104, CancellationToken.None);
        var deletions = await Audit.GetGuestDeletionsAsync("dc1", [104, 999], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(deletion?.Name, Is.EqualTo("compta2"));
            Assert.That(deletions.Keys, Is.EqualTo(new[] { 104 }));
        });
    }

    private static void AssertFull(AuditEntryDto entry, string type, string id, DateTimeOffset at) => Assert.Multiple(() =>
    {
        Assert.That(entry.Id, Is.GreaterThan(0));
        Assert.That(entry.Timestamp, Is.EqualTo(at).Within(TimeSpan.FromMilliseconds(1)));
        Assert.That(entry.UserId, Is.EqualTo("user:am"));
        Assert.That(entry.UserEmail, Is.EqualTo("am@example.com"));
        Assert.That(entry.Action, Is.EqualTo(AuditActions.Start));
        Assert.That(entry.EntityType, Is.EqualTo(type));
        Assert.That(entry.EntityId, Is.EqualTo(id));
        Assert.That(entry.EntityName, Is.EqualTo("compta2"));
        Assert.That(entry.DatacenterId, Is.EqualTo("dc1"));
        Assert.That(entry.DatacenterName, Is.EqualTo("Paris"));
        Assert.That(entry.Details, Is.EqualTo("détail"));
        Assert.That(entry.DetailParts, Is.EqualTo("[\"a\"]"));
        Assert.That(entry.Success, Is.False);
        Assert.That(entry.DurationMs, Is.EqualTo(1234));
        Assert.That(entry.Upid, Is.EqualTo("UPID:pve1:0001"));
        Assert.That(entry.TaskStatus, Is.EqualTo("OK"));
        Assert.That(entry.OperationNumber, Is.EqualTo("26A-9"));
    });

    private static AuditRecord Full(string type, string id, DateTimeOffset at) => Row(type, id, AuditActions.Start, at, "26A-9") with
    {
        Details = "détail", DetailParts = "[\"a\"]", Success = false, DurationMs = 1234, Upid = "UPID:pve1:0001", TaskStatus = "OK"
    };

    private static AuditRecord Row(string type, string id, string action, DateTimeOffset at, string number, string? datacenter = "dc1") => new()
    {
        Timestamp = at, UserId = "user:am", UserEmail = "am@example.com", Action = action, EntityType = type, EntityId = id, EntityName = "compta2",
        DatacenterId = datacenter, DatacenterName = datacenter is null ? null : "Paris", Success = true, OperationNumber = number
    };
}
