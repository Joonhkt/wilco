using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Proxmox connector: certificate check of a WebSocket to a cluster member, failover state after a download, HTTP proxy masked.</summary>
[TestFixture]
public sealed class DatacenterNodeConnectorTests
{
    [Test]
    public void WebSocketValidation_WhenEntryDoorDown_ShouldUseMemberFingerprint()
    {
        using var member = SelfSigned();
        var connection = new ProxmoxConnection
        {
            DatacenterId = "dc", DatacenterName = "dc", ApiUrl = "https://pve1.test:8006", TokenId = "a@pve!b", TokenSecret = "s", VerifyTls = true,
            TlsFingerprint = string.Join(':', Enumerable.Repeat("00", 32)),
            MemberFingerprints = new Dictionary<string, string> { ["pve2.test"] = ProxmoxHttpHandlerFactory.Fingerprint(member) }
        };

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxHttpHandlerFactory.ValidateSocket(connection, null, member, null, SslPolicyErrors.RemoteCertificateChainErrors, new Uri("wss://pve2.test:8006/x")), Is.True,
                "le membre contacté a son empreinte apprise");
            Assert.That(ProxmoxHttpHandlerFactory.ValidateSocket(connection, null, member, null, SslPolicyErrors.RemoteCertificateChainErrors, new Uri("wss://inconnu.test:8006/x")), Is.False,
                "hôte inconnu : l'empreinte épinglée du datacenter");
        });
    }

    [Test]
    public async Task TelechargementReussiEffaceLEtatDeBascule()
    {
        var entries = new EntryFailover(["https://pve1.test:8006"], TimeProvider.System);
        entries.Failed(0, "boom");
        var connection = new ProxmoxConnection
        {
            DatacenterId = "dc", DatacenterName = "dc", ApiUrl = "https://pve1.test:8006", TokenId = "a@pve!b", TokenSecret = "s"
        };
        using var http = new HttpClient(new Handler());
        var transport = new HttpProxmoxTransport(connection, http, entries, (_, _) => Task.CompletedTask, NullLogger.Instance);

        await using var download = await transport.DownloadAsync("nodes/pve1/file", null, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.That(entries.Snapshot()[0].DownSince, Is.Null, "l'accès répond : il n'est plus compté en panne");
    }

    [Test]
    public void HttpProxy_WhenCredentials_ShouldMaskThem()
    {
        var read = ClusterConfigParsers.Options(JsonDocument.Parse("""{"http_proxy":"http://admin:s3cret@proxy.test:3128"}""").RootElement).Values;

        Assert.Multiple(() =>
        {
            Assert.That(read.HttpProxy, Does.Not.Contain("s3cret").And.Not.Contain("admin"));
            Assert.That(read.HttpProxy, Is.EqualTo("http://***@proxy.test:3128"));
            Assert.That(ProxmoxValidator_HttpProxy(read.HttpProxy), Is.Null, "la valeur masquée renvoyée telle quelle reste valide");
        });
    }

    [Test]
    public void RestoreProxyCredentials_WhenTheMaskComesBack_ShouldPutTheRealOnesBack()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterOptionsRules.RestoreProxyCredentials("http://***@proxy.test:3128", "http://admin:s3cret@proxy.test:3128"), Is.EqualTo("http://admin:s3cret@proxy.test:3128"));
            Assert.That(ClusterOptionsRules.RestoreProxyCredentials("http://***@PROXY.test:3128", "http://admin:s3cret@proxy.test:3128"), Is.EqualTo("http://admin:s3cret@PROXY.test:3128"));
            Assert.That(ClusterOptionsRules.RestoreProxyCredentials("http://new:pw@autre.test", "http://admin:s3cret@proxy.test:3128"), Is.EqualTo("http://new:pw@autre.test"));
            Assert.That(ClusterOptionsRules.RestoreProxyCredentials("http://proxy.test:3128", "http://admin:s3cret@proxy.test:3128"), Is.EqualTo("http://proxy.test:3128"));
            Assert.That(ClusterOptionsRules.MaskProxy("http://proxy.test:3128"), Is.EqualTo("http://proxy.test:3128"));
        });
    }

    [TestCase("http://***@autre.test:3128")]
    [TestCase("http://***@proxy.test:8080")]
    [TestCase("http://***@proxy.test:3128/autre")]
    public void RestoreProxyCredentials_WhenHostChanges_ShouldNotCarryCredentials(string wanted)
    {
        var restored = ClusterOptionsRules.RestoreProxyCredentials(wanted, "http://admin:s3cret@proxy.test:3128");

        Assert.That(restored, Does.Not.Contain("admin").And.Not.Contain("s3cret").And.Not.Contain("***"));
    }

    [Test]
    public void ProxyCredentialsDropped_WhenTheMaskComesBackForAnotherProxy_ShouldBeRefusedNotSilentlySent()
    {
        const string real = "http://admin:s3cret@proxy.test:3128";
        Assert.Multiple(() =>
        {
            Assert.That(ClusterOptionsRules.ProxyCredentialsDropped("http://***@autre.test:3128", real), Is.True);
            Assert.That(ClusterOptionsRules.ProxyCredentialsDropped("http://***@proxy.test:3128", real), Is.False);
            Assert.That(ClusterOptionsRules.ProxyCredentialsDropped("http://autre.test:3128", real), Is.False, "sans masque : saisie claire d'une adresse sans identifiant");
        });
    }

    private static string? ProxmoxValidator_HttpProxy(string? value) => global::Entities.Validation.ProxmoxValidator.HttpProxy(value);

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=pve.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("contenu") });
    }
}
