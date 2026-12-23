using Entities.Interfaces;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Actions on an OSD: unreadable Ceph is reported as such, not as "osd.N not found".</summary>
[TestFixture]
public sealed class CephSetupServiceTests
{
    [Test]
    public async Task OsdInfoAsync_WhenCephIsUnreadable_ShouldSayCephErrorInsteadOfUnknownOsd()
    {
        var record = TestData.Datacenter();
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(record.Id, Arg.Any<CancellationToken>()).Returns(record);
        inventory.GetNodesAsync(record, Arg.Any<CancellationToken>()).Returns(new List<NodeSummary>());
        var ceph = Substitute.For<ICephService>();
        ceph.GetOverviewAsync(record.Id, true, Arg.Any<CancellationToken>())
            .Returns(new CephOverviewDto { Datacenter = record.ToRef(), Error = "Proxmox injoignable" });
        var clients = Substitute.For<IProxmoxClientFactory>();
        var audit = Substitute.For<IAuditService>();
        var settings = Substitute.For<ISettingsService>();
        var ssh = new NodeSshService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IEncryptionService>(),
            Substitute.For<Wilco.Connecteur.Coffre.ICoffreSecrets>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), inventory, clients, new SimulatedNodeShell(clients), audit,
            Options.Create(new WilcoOptions()), TimeProvider.System, NullLogger<NodeSshService>.Instance);
        var installer = new CephInstallRunner(clients, audit, settings, TimeProvider.System,
            NullLogger<CephInstallRunner>.Instance);
        var service = new CephSetupService(inventory, clients, ceph, Substitute.For<IJobRunner>(), Substitute.For<ITaskTracker>(), audit, settings,
            installer, ssh, TimeProvider.System);

        var error = await Assert.ThrowsAsync<ApiException>(() => service.OsdInfoAsync(record.Id, 5, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.StatusCode, Is.EqualTo(409));
            Assert.That(error.Message, Is.EqualTo("Proxmox injoignable"));
        });
    }
}
