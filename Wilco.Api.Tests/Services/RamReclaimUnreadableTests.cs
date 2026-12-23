using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>"Free the RAM" analysis when Proxmox answers no read: the error, never an empty analysis kept.</summary>
[TestFixture]
public sealed class RamReclaimUnreadableTests
{
    private static (RamReclaimService Service, IProxmoxClientFactory Clients) Service()
    {
        var dc = TestData.Datacenter();
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(dc.Id, Arg.Any<CancellationToken>()).Returns(dc);
        inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns(new[]
        {
            new GuestSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, VmId = 100, Type = GuestType.Qemu, Name = "a", Node = "pve1", Status = "running" },
            new GuestSummary { DatacenterId = dc.Id, DatacenterName = dc.Name, VmId = 101, Type = GuestType.Qemu, Name = "b", Node = "pve1", Status = "running" }
        });
        inventory.GetNodesAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<NodeSummary>());
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => throw new ApiException("PROXMOX_UNREACHABLE", "Proxmox injoignable", 503));
        var service = new RamReclaimService(inventory, Substitute.For<IGuestOperationsService>(), Substitute.For<IGuestCommandService>(),
            new NoShell(), clients, Substitute.For<IJobRunner>(),
            CatalogSettings.With((RamReclaimSettings.FactsKeepSeconds, 120)), Substitute.For<IAuditService>(), new RamReclaimProgressStore(),
            Substitute.For<IRamReclaimInflationStore>(), NullLogger<RamReclaimService>.Instance);
        return (service, clients);
    }

    [Test]
    public async Task AnalyseAsync_WhenNoVmCanBeRead_ShouldFailAndNotKeepAnEmptyAnalysis()
    {
        var (service, clients) = Service();

        var first = await CatchAsync(service);
        var second = await CatchAsync(service);

        Assert.That(first.StatusCode, Is.EqualTo(503));
        Assert.That(second.StatusCode, Is.EqualTo(503), "pas d'analyse vide gardée : la lecture est refaite");
        clients.Received(4).CreateReader(Arg.Any<DatacenterRecord>());
    }

    private static async Task<ApiException> CatchAsync(RamReclaimService service)
    {
        try
        {
            await service.AnalyseAsync("dc1", null, false, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            return ex;
        }

        throw new AssertionException("L'analyse aurait dû échouer.");
    }

    private sealed class NoShell : IGuestCommandShell
    {
        public Task<string?> ProblemAsync(GuestContext context, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<NodeSshRun> RunAsync(GuestContext context, AppUser user, string argument, string auditDetails, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
