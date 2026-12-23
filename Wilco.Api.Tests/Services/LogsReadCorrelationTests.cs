using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>A read of the Logs page sets a same identifier (correlation) on the audit entries it writes.</summary>
[TestFixture]
public sealed class LogsReadCorrelationTests
{
    private readonly List<string?> _Seen = [];

    private ILogsService Service()
    {
        var dc = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://x", TokenId = "t", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetNodesAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<NodeSummary>());
        inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns(
        [
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "Labo", VmId = 100, Type = GuestType.Qemu, Name = "a", Status = "running" },
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "Labo", VmId = 101, Type = GuestType.Qemu, Name = "b", Status = "running" }
        ]);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var docker = Substitute.For<IDockerService>();
        docker.SearchAsync(Arg.Any<AppUser>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<DockerSearchItemDto>());
        var commands = Substitute.For<IGuestCommandService>();
        commands.ReadErrorsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Do<AppUser>(u => { lock (_Seen) _Seen.Add(u.CorrelationId); }), Arg.Any<CancellationToken>())
            .Returns(new GuestCommandResultDto { Target = "x" });
        return new LogsService(datacenters, inventory,
            new DirectLogStore(inventory, Substitute.For<IProxmoxClientFactory>(), commands, docker, Substitute.For<ISettingsService>(), TimeProvider.System, NullLogger<DirectLogStore>.Instance), docker, access, Substitute.For<ILogAlertService>(),
            Substitute.For<ISettingsService>(), TimeProvider.System, Substitute.For<IHttpContextAccessor>(), new LogReadCache(), new LoadReportProgressStore(TimeProvider.System),
            new LoadReportEtaStore(Substitute.For<ISettingsService>()), NullLogger<LogsService>.Instance);
    }

    [Test]
    public async Task ReadAsync_WhenSeveralVmsAreRead_ShouldGiveThemTheSameIdentifierAndAnotherOnTheNextRead()
    {
        var service = Service();
        var user = new AppUser("u1", "a@b.c", [], null, "request-1");

        await service.ReadAsync(new LogsQuery { Hours = 1 }, user, CancellationToken.None);
        var first = _Seen.ToList();
        _Seen.Clear();
        await service.ReadAsync(new LogsQuery { Hours = 1 }, user, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Has.Count.EqualTo(2));
            Assert.That(first.Distinct().Count(), Is.EqualTo(1), "même identifiant pour toute la lecture");
            Assert.That(AuditLogsRead.IsRead(first[0]), Is.True);
            Assert.That(_Seen.Distinct().Single(), Is.Not.EqualTo(first[0]), "lecture suivante : autre identifiant");
        });
    }
}
