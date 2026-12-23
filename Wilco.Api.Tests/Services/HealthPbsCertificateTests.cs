using System.Net;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Services;

/// <summary>Health, default certificate of a PBS: a token without Sys.Audit (403) gives "missing right", not an error; another failure
/// remains an error.</summary>
[TestFixture]
public sealed class HealthPbsCertificateTests
{
    private sealed class StatusHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { ReasonPhrase = status.ToString(), Content = new StringContent(body), RequestMessage = request });
    }

    private static async Task<(IReadOnlyList<NodeCertificateDto>? Result, Exception? Error)> ReadAsync(HttpStatusCode status, string body)
    {
        var record = TestData.Datacenter("pbs1");
        var datacenters = Substitute.For<IDatacenterRepository>();
        using var handler = new StatusHandler(status, body);
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => handler);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        using var factory = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(), datacenters,
            Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
        try
        {
            return (await HealthService.ReadPbsCertificatesAsync(factory.CreateReader(record), DateTimeOffset.UtcNow, 30, 7, CancellationToken.None), null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }

    [Test]
    public async Task ReadPbsCertificatesAsync_WhenTheTokenLacksSysAudit_ShouldReturnNullInsteadOfFailing()
    {
        var (result, error) = await ReadAsync(HttpStatusCode.Forbidden, """{"data":null}""");
        Assert.Multiple(() =>
        {
            Assert.That(error, Is.Null);
            Assert.That(result, Is.Null);
        });
    }

    [Test]
    public async Task ReadPbsCertificatesAsync_WhenProxmoxFailsOtherwise_ShouldStillThrow()
    {
        var (_, error) = await ReadAsync(HttpStatusCode.InternalServerError, """{"data":null}""");
        Assert.That(error, Is.InstanceOf<ProxmoxApiException>());
    }

    [Test]
    public async Task ReadPbsCertificatesAsync_WhenTheListIsReadable_ShouldReturnTheCertificates()
    {
        var (result, error) = await ReadAsync(HttpStatusCode.OK, """{"data":[{"filename":"proxy.pem","subject":"CN=pbs","issuer":"CN=pbs"}]}""");
        Assert.Multiple(() =>
        {
            Assert.That(error, Is.Null);
            Assert.That(result, Has.Count.EqualTo(1));
        });
    }
}
