using Wilco.Connecteur.Proxmox;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class ProxmoxClientHelpersTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ReadSdnAsync_WhenOneVnetSubnetsFail_ShouldStillOfferEveryVnet", ReadSdnAsync_WhenOneVnetSubnetsFail_ShouldStillOfferEveryVnet),
            ("TlsValidation_WhenFingerprintPinned_ShouldAcceptOnlyThatCertificate", () => { TlsValidation_WhenFingerprintPinned_ShouldAcceptOnlyThatCertificate(); return Task.CompletedTask; }),
            ("TlsValidation_WhenNotPinned_ShouldOnlyAcceptARecognisedCertificate", () => { TlsValidation_WhenNotPinned_ShouldOnlyAcceptARecognisedCertificate(); return Task.CompletedTask; }),
            ("ParseRefusals_ShouldTranslateUnavailableStorages", () => { ParseRefusals_ShouldTranslateUnavailableStorages(); return Task.CompletedTask; }),
            ("ErrorParser_ShouldCombineReasonMessageAndFieldErrors", () => { ErrorParser_ShouldCombineReasonMessageAndFieldErrors(); return Task.CompletedTask; }),
            ("WithQuery_ShouldEscapeAndSkipNulls", () => { WithQuery_ShouldEscapeAndSkipNulls(); return Task.CompletedTask; }),
            ("ErrorParser_WhenBodyNotJson_ShouldKeepReason", () => { ErrorParser_WhenBodyNotJson_ShouldKeepReason(); return Task.CompletedTask; }),
            ("""IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject ("Internal Server Error — create pool failed: pool 'labo' already exists", true)""", () => { IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject("Internal Server Error — create pool failed: pool 'labo' already exists", true); return Task.CompletedTask; }),
            ("""IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject ("unable to create VM 120: config file Already Exists", true)""", () => { IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject("unable to create VM 120: config file Already Exists", true); return Task.CompletedTask; }),
            ("""IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject ("pool 'labo' does not exist", false)""", () => { IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject("pool 'labo' does not exist", false); return Task.CompletedTask; }),
            ("""IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject ("", false)""", () => { IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject("", false); return Task.CompletedTask; }),
            ("IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject (null, false)", () => { IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject(null, false); return Task.CompletedTask; }),
            ("""IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt ("Parameter verification failed. — upid : no such task", true)""", () => { IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt("Parameter verification failed. — upid : no such task", true); return Task.CompletedTask; }),
            ("""IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt ("no such task 'UPID:pve1:0001:0002:6A000000:qmstart:100:root@pam:'", true)""", () => { IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt("no such task 'UPID:pve1:0001:0002:6A000000:qmstart:100:root@pam:'", true); return Task.CompletedTask; }),
            ("""IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt ("unable to open file - No such file or directory", true)""", () => { IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt("unable to open file - No such file or directory", true); return Task.CompletedTask; }),
            ("""IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt ("VM 100 already running", false)""", () => { IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt("VM 100 already running", false); return Task.CompletedTask; }),
            ("""IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt ("OK", false)""", () => { IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt("OK", false); return Task.CompletedTask; }),
            ("IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt (null, false)", () => { IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt(null, false); return Task.CompletedTask; }));

        async Task ReadSdnAsync_WhenOneVnetSubnetsFail_ShouldStillOfferEveryVnet()
        {
            Task<JsonElement> Get(string path, CancellationToken _) => path switch
            {
                "cluster/sdn/vnets" => Task.FromResult(JsonSerializer.Deserialize<JsonElement>("""[{"vnet":"vnet20","tag":20},{"vnet":"vnet30","tag":30}]""")),
                "cluster/sdn/vnets/vnet20/subnets" => Task.FromResult(JsonSerializer.Deserialize<JsonElement>("""[{"cidr":"10.0.20.0/24","gateway":"10.0.20.1"}]""")),
                _ => throw new ProxmoxApiException("PROXMOX_ERROR", "timeout", 502, null, null, path)
            };

            var sdn = await GuestOperationsService.ReadSdnAsync(Get, "Paris", NullLogger.Instance, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(sdn.Vnets.Select(v => v.Name), Is.EqualTo(new[] { "vnet20", "vnet30" }));
                Assert.That(sdn.Subnets.Select(s => (s.Vnet, s.Cidr)), Is.EqualTo(new[] { ("vnet20", "10.0.20.0/24") }));
            });
        }

        void TlsValidation_WhenFingerprintPinned_ShouldAcceptOnlyThatCertificate()
        {
            using var certificate = SelfSigned();
            var fingerprint = ProxmoxHttpHandlerFactory.Fingerprint(certificate);
            var pinned = Connection(verifyTls: true, fingerprint);
            var other = Connection(verifyTls: true, string.Join(':', Enumerable.Repeat("00", 32)));
            var capture = new CertificateCapture();

            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxHttpHandlerFactory.Validate(pinned, certificate, SslPolicyErrors.RemoteCertificateChainErrors, capture), Is.True);
                Assert.That(capture.Fingerprint, Is.EqualTo(fingerprint));
                Assert.That(ProxmoxHttpHandlerFactory.Validate(other, certificate, SslPolicyErrors.None, null), Is.False);
            });
        }

        void TlsValidation_WhenNotPinned_ShouldOnlyAcceptARecognisedCertificate()
        {
            using var certificate = SelfSigned();
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxHttpHandlerFactory.Validate(Connection(true, null), certificate, SslPolicyErrors.RemoteCertificateChainErrors, null), Is.False);
                Assert.That(ProxmoxHttpHandlerFactory.Validate(Connection(false, null), certificate, SslPolicyErrors.RemoteCertificateChainErrors, null), Is.False,
                    "saved with do not verify: refused all the same");
                Assert.That(ProxmoxHttpHandlerFactory.Validate(Connection(false, null), certificate, SslPolicyErrors.None, null), Is.True);
                Assert.That(ProxmoxHttpHandlerFactory.Validate(Connection(true, null), certificate, SslPolicyErrors.None, null), Is.True);
            });
        }

        void ParseRefusals_ShouldTranslateUnavailableStorages()
        {
            using var document = JsonDocument.Parse("""{"n2":{"unavailable_storages":["zfs-fast","local"]},"n3":{}}""");
            var refusals = GuestOperationsService.ParseRefusals(document.RootElement).ToDictionary(r => r.Node, r => r.Reasons);

            Assert.Multiple(() =>
            {
                Assert.That(refusals["n2"].Single(), Does.Contain("zfs-fast, local"));
                Assert.That(refusals.ContainsKey("n3"), Is.False, "objet vide = aucun motif (Proxmox 9 liste tous les noeuds)");
            });
        }

        void ErrorParser_ShouldCombineReasonMessageAndFieldErrors()
        {
            var message = ProxmoxErrorParser.Message("Parameter verification failed.",
                """{"data":null,"errors":{"target":"no such cluster node 'pve9'"},"message":"Parameter verification failed.\n"}""");

            Assert.That(message, Is.EqualTo("Parameter verification failed. — target : no such cluster node 'pve9'"));
        }

        void WithQuery_ShouldEscapeAndSkipNulls() =>
            Assert.That(ProxmoxClient.WithQuery("nodes/n1/tasks", new Dictionary<string, string?> { ["vmid"] = "100", ["x"] = null, ["q"] = "a b" }),
                Is.EqualTo("nodes/n1/tasks?vmid=100&q=a%20b"));

        void ErrorParser_WhenBodyNotJson_ShouldKeepReason() =>
            Assert.That(ProxmoxErrorParser.Message("VM 100 already running", "<html>proxy</html>"), Is.EqualTo("VM 100 already running"));

        void IsAlreadyExists_WhenProxmoxRefusesACreation_ShouldRecognizeAnExistingObject(string? message, bool expected) =>
            Assert.That(ProxmoxErrorParser.IsAlreadyExists(message), Is.EqualTo(expected));

        void IsMissingTask_WhenProxmoxNoLongerKnowsTheTask_ShouldRecognizeIt(string? message, bool expected) =>
            Assert.That(ProxmoxErrorParser.IsMissingTask(message), Is.EqualTo(expected));
    }

    private static ProxmoxConnection Connection(bool verifyTls, string? fingerprint) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", ApiUrl = "https://pve:8006", TokenId = "a@pve!b", TokenSecret = "s", VerifyTls = verifyTls,
        TlsFingerprint = fingerprint
    };

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=pve.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
