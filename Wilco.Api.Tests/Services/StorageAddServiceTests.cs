using System.Net;
using Entities.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Add a storage": the address of a PBS is also checked after name resolution, before any connection from the API.</summary>
[TestFixture]
public sealed class StorageAddServiceTests
{
    private static StorageAddService Service(IProxmoxClientFactory clients, IPAddress[] resolved)
    {
        var pbs = Substitute.For<IPbsServerRepository>();
        pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        return new StorageAddService(Substitute.For<IInventoryService>(), clients, pbs, null!, null!, null!, null!, null!, TimeProvider.System,
            NullLogger<StorageAddService>.Instance, (_, _) => Task.FromResult(resolved));
    }

    [Test]
    public async Task PbsFingerprint_WhenNameResolvesToForbiddenAddress_ShouldRefuseWithoutConnecting()
    {
        var clients = Substitute.For<IProxmoxClientFactory>();
        var service = Service(clients, [IPAddress.Parse("169.254.169.254")]);

        var ex = await Assert.ThrowsAsync<ApiException>(() => service.PbsFingerprintAsync("dc1", "pbs.example.test", CancellationToken.None));

        Assert.That(ex!.Message, Is.EqualTo(Messages.Validation_Webhook_Forbidden));
        clients.DidNotReceiveWithAnyArgs().CreateForTest(default!, default!);
    }

    /// <summary>DNS rebinding: a name verified public before the probe, then resolved to the loopback at connection time, is refused at
    /// connection.</summary>
    [Test]
    public async Task PbsFingerprint_WhenNameResolvesPublicThenLoopback_ShouldRefuseAtConnection()
    {
        var answers = new Queue<IPAddress[]>([[IPAddress.Parse("203.0.113.10")], [IPAddress.Loopback]]);
        var pbs = Substitute.For<IPbsServerRepository>();
        pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        Func<DnsEndPoint, CancellationToken, ValueTask<Stream>>? connect = null;
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateForTest(Arg.Any<Wilco.Connecteur.Proxmox.ProxmoxConnection>(), Arg.Any<Wilco.Connecteur.Proxmox.CertificateCapture>(),
                Arg.Do<Func<DnsEndPoint, CancellationToken, ValueTask<Stream>>?>(c => connect = c))
            .Returns(_ => throw new InvalidOperationException("sonde arrêtée par le test"));
        var service = new StorageAddService(Substitute.For<IInventoryService>(), clients, pbs, null!, null!, null!, null!, null!, TimeProvider.System,
            NullLogger<StorageAddService>.Instance, (_, _) => Task.FromResult(answers.Dequeue()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PbsFingerprintAsync("dc1", "pbs.example.test", CancellationToken.None));

        Assert.That(connect, Is.Not.Null, "la sonde reçoit la garde de connexion");
        await Assert.ThrowsAsync<HttpRequestException>(async () => await connect!(new DnsEndPoint("pbs.example.test", 8007), CancellationToken.None));
    }
}
