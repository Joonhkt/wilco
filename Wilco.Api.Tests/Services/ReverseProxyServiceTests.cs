using Entities.Interfaces;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Reverse proxies found automatically: never declared twice, even by two pages opened together.</summary>
[TestFixture]
public sealed class ReverseProxyServiceTests
{
    [Test]
    public async Task DetectAsync_WhenTwoPagesOpenTogether_ShouldDeclareTheProxyOnce()
    {
        var store = new GatedStore();
        var services = Substitute.For<IGuestServicesService>();
        services.GetAllAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new DatacenterServicesDto
            {
                DatacenterId = "dc-1", Enabled = true,
                Guests = [new GuestServicesDto { VmId = 120, Name = "proxy", Address = "192.0.2.10", Services = [new GuestServiceDto { Port = 443, Name = "Traefik" }] }]
            }
        ]);
        using var service = Create(store, services);

        var first = service.DetectAsync(CancellationToken.None);
        var second = service.DetectAsync(CancellationToken.None);
        store.Gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.That(store.Saves, Is.EqualTo(1));
    }

    private static ReverseProxyService Create(IReverseProxyStore store, IGuestServicesService services)
    {
        var clients = Substitute.For<IProxmoxClientFactory>();
        var ssh = new NodeSshService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IEncryptionService>(),
            Substitute.For<Wilco.Connecteur.Coffre.ICoffreSecrets>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), Substitute.For<IInventoryService>(), clients,
            new SimulatedNodeShell(clients), Substitute.For<IAuditService>(), Options.Create(new WilcoOptions()), TimeProvider.System,
            NullLogger<NodeSshService>.Instance);
        return new ReverseProxyService(store, new NetworkApplianceHttp(Substitute.For<IHttpClientFactory>(), TimeProvider.System),
            new SimulatedReverseProxyShell(Substitute.For<IHttpClientFactory>(), Options.Create(new ReverseProxyDemoOptions())), null!, services, ssh,
            Substitute.For<ISettingsService>(), Substitute.For<IAuditService>(), Substitute.For<IAccessContext>(), TimeProvider.System,
            NullLogger<ReverseProxyService>.Instance, new EndpointUrlRules(true), null!);
    }

    /// <summary>Proxy database: each save waits for the gate, like a slow write.</summary>
    private sealed class GatedStore : IReverseProxyStore
    {
        private readonly List<ReverseProxyDto> _Saved = [];

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Saves { get; private set; }

        public Task<IReadOnlyList<ReverseProxyDto>> GetAllAsync(CancellationToken ct)
        {
            lock (_Saved)
                return Task.FromResult<IReadOnlyList<ReverseProxyDto>>([.. _Saved]);
        }

        public Task<IReadOnlyList<ReverseProxyTarget>> GetTargetsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ReverseProxyTarget>>([]);

        public async Task<ReverseProxyDto?> SaveAsync(string? id, ReverseProxyRequest request, string by, CancellationToken ct)
        {
            lock (_Saved)
                Saves++;
            await Gate.Task;
            var proxy = new ReverseProxyDto { Id = Guid.NewGuid().ToString("N"), Name = request.Name, Kind = request.Kind, Address = request.Address };
            lock (_Saved)
                _Saved.Add(proxy);
            return proxy;
        }

        public Task<ReverseProxyDto?> DeleteAsync(string id, CancellationToken ct) => Task.FromResult<ReverseProxyDto?>(null);
        public Task ForgetSecretAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct) => Task.CompletedTask;
    }
}
