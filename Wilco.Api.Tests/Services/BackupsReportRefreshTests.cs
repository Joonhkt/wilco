using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class BackupsReportRefreshTests
{
    [Test]
    public async Task GetAsync_WhenAForcedReadIsCancelledBeforeReading_ShouldNotConsumeTheDelayOfTheNextOne()
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([]));
        using var service = new BackupsReportService(datacenters, Substitute.For<IPbsServerRepository>(), Substitute.For<IInventoryService>(),
            Substitute.For<IClientState>(), new NoPlanner(), Substitute.For<IProxmoxClientFactory>(),
            Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IAccessContext>(), Substitute.For<ILaboService>(),
            Substitute.For<ISettingsService>(), TimeProvider.System, NullLogger<BackupsReportService>.Instance);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        Assert.That(async () => await service.GetAsync(true, cancelled.Token), Throws.InstanceOf<OperationCanceledException>());
        try
        {
            await service.GetAsync(true, CancellationToken.None);
        }
        catch (Exception)
        {
            // The rest of the read is not the point: only the launched reread matters.
        }

        await datacenters.Received(1).GetAllAsync(Arg.Any<CancellationToken>());
    }

    private sealed class NoPlanner : IBackupRunReports
    {
        public Task<global::Entities.Models.BackupPlannerDto> GetAllAsync(CancellationToken ct) => Task.FromResult(new global::Entities.Models.BackupPlannerDto());

        public Task<global::Entities.Models.BackupRunReportDto> ReportAsync(string datacenterId, global::Entities.Models.BackupRunDto run, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
