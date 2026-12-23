using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Certificate installed or ACME enabled: a request cancelled in the middle of a write leaves a failure audit line.</summary>
[TestFixture]
public sealed class CertificatesServiceCancelTests
{
    [Test]
    public async Task ActivateAcmeAsync_WhenTheRequestIsCancelledDuringTheWrite_ShouldAuditTheFailureAndRethrow()
    {
        var datacenter = new DatacenterRecord { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(datacenter);
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateWriter(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>()).Returns(_ => throw new OperationCanceledException());
        var audit = Substitute.For<IAuditService>();
        var service = new CertificatesService(Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), Substitute.For<IGatusClient>(),
            Substitute.For<IDbContextFactory<WilcoDbContext>>(), inventory, clients, Substitute.For<ITaskTracker>(), audit, Substitute.For<ISettingsService>(),
            TimeProvider.System, NullLogger<CertificatesService>.Instance);

        Assert.That(() => service.ActivateAcmeAsync("dc1", "pve1",
            new AcmeActivationRequest { Account = "default", Email = "a@example.com", Domain = "pve1.example.com" }, AppUser.System, CancellationToken.None), Throws.InstanceOf<OperationCanceledException>());

        await audit.Received(1).LogAsync(AppUser.System, Arg.Any<string>(), Arg.Any<string>(), "pve1", Arg.Is<AuditContext>(c => !c.Success));
    }
}
