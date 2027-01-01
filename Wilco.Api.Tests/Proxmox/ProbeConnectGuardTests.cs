using System.Net;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Connecteur;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Test client of an entered address: the opening of each TCP connection goes through the given guard, down to the HTTP handler.</summary>
[TestFixture]
public sealed class ProbeConnectGuardTests
{
    private static readonly ProxmoxConnection _Probe = new()
    {
        DatacenterId = "probe", DatacenterName = "pbs.example.test", ApiUrl = "https://pbs.example.test:8007", TokenId = "probe@pbs!probe", TokenSecret = "-",
        Kind = EndpointKind.Pbs
    };

    private static ValueTask<Stream> Refuse(DnsEndPoint endPoint, CancellationToken ct) => throw new HttpRequestException(endPoint.Host);

    [Test]
    public void Create_WhenAConnectGuardIsGiven_ShouldUseItForEachConnection()
    {
        var settings = Substitute.For<IConnecteurSettings>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(5);
        var factory = new ProxmoxHttpHandlerFactory(settings);

        using var guarded = (SocketsHttpHandler)factory.Create(_Probe, null, Refuse);
        using var plain = (SocketsHttpHandler)factory.Create(_Probe);

        Assert.Multiple(() =>
        {
            Assert.That(guarded.ConnectCallback, Is.Not.Null);
            Assert.That(plain.ConnectCallback, Is.Null);
            Assert.That(guarded.UseProxy, Is.False, "un proxy résoudrait le nom à la place de la garde");
        });
    }

    [Test]
    public void CreateForTest_WhenAConnectGuardIsGiven_ShouldPassItToTheHandler()
    {
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>(), Arg.Any<Func<DnsEndPoint, CancellationToken, ValueTask<Stream>>?>())
            .Returns(_ => new HttpClientHandler());
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(5);
        using var factory = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
        Func<DnsEndPoint, CancellationToken, ValueTask<Stream>> guard = Refuse;

        factory.CreateForTest(_Probe, new CertificateCapture(), guard);

        handlers.Received(1).Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>(), guard);
    }

    [Test]
    public async Task ReadRemoteFingerprint_WhenProbing_ShouldGuardEachConnection()
    {
        var repository = Substitute.For<IPbsServerRepository>();
        repository.GetAsync("pbs1", Arg.Any<CancellationToken>()).Returns(new DatacenterRecord
        {
            Id = "pbs1", Name = "PBS", ApiUrl = "https://pbs.example.test:8007", TokenId = "t@pbs!x", TokenSecret = "s"
        });
        repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        Func<DnsEndPoint, CancellationToken, ValueTask<Stream>>? connect = null;
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateForTest(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture>(), Arg.Do<Func<DnsEndPoint, CancellationToken, ValueTask<Stream>>?>(c => connect = c))
            .Returns(_ => throw new InvalidOperationException("sonde arrêtée par le test"));
        var service = new PbsService(repository, null!, null!, null!, clients, null!, null!, null!, null!, null!, null!, null!, null!, null!, TimeProvider.System,
            NullLogger<PbsService>.Instance, null!, null!, null!);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadRemoteFingerprintAsync("pbs1", "remote.example.test", null, CancellationToken.None));

        Assert.That(connect, Is.Not.Null, "la sonde reçoit la garde de connexion");
        await Assert.ThrowsAsync<HttpRequestException>(async () => await connect!(new DnsEndPoint("127.0.0.1", 8007), CancellationToken.None));
    }

    [Test]
    public async Task KeyedLocks_WhenReleased_ShouldForgetTheKey()
    {
        var locks = new KeyedLocks();

        var first = await locks.EnterAsync("a", CancellationToken.None);
        var second = locks.EnterAsync("a", CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(second.IsCompleted, Is.False, "même clé : attend");
            Assert.That(locks.Count, Is.EqualTo(1));
        });
        first.Dispose();
        (await second).Dispose();

        Assert.That(locks.Count, Is.Zero, "aucune clé gardée une fois tout rendu");
    }
}
