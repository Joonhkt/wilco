using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Silencing of notifications per datacenter: an unreadable database silences nothing (the send goes out), whatever the
/// failure.</summary>
[TestFixture]
public sealed class NotificationSilenceServiceTests
{
    private sealed class BrokenRead(string message) : DbException(message);

    private static NotificationSilenceService Service(Exception failure)
    {
        var contexts = Substitute.For<IDbContextFactory<WilcoDbContext>>();
        contexts.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns<WilcoDbContext>(_ => throw failure);
        return new NotificationSilenceService(Substitute.For<IInventoryService>(), Substitute.For<IDatacenterRepository>(), contexts, Substitute.For<IAuditService>(),
            Substitute.For<ISettingsService>(), TimeProvider.System, NullLogger<NotificationSilenceService>.Instance);
    }

    [TestCase(typeof(BrokenRead))]
    [TestCase(typeof(InvalidOperationException))]
    [TestCase(typeof(DbUpdateException))]
    public async Task IsSilenced_WhenDatabaseUnreadable_ShouldReturnNone(Type failure)
    {
        var silenced = await Service((Exception)(failure == typeof(BrokenRead) ? new BrokenRead("connexion perdue") : Activator.CreateInstance(failure)!)).SilencedNamesAsync(CancellationToken.None);

        Assert.That(silenced, Is.Empty, "base illisible : aucun silence, l'envoi part");
    }

    [Test]
    public async Task IsSilenced_WhenTheCallerCancels_ShouldStillCancel()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Service(new OperationCanceledException(stop.Token)).SilencedNamesAsync(stop.Token));
    }
}
