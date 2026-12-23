using Wilco.Connecteur.Proxmox;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Pinned cluster CA: every certificate it has signed is accepted (any node, renewed certificate), nothing else.
///     CA and node certificates are generated in the test.
/// </summary>
[TestFixture]
public sealed class TlsTrustTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenCaPinned_ShouldIgnoreSystemErrorsFingerprintAndHostname", Validate_WhenCaPinned_ShouldIgnoreSystemErrorsFingerprintAndHostname),
            ("ChainsToPinnedCa_WhenOtherNodeOrRenewedCertificate_ShouldAcceptWithoutHostCheck", ChainsToPinnedCa_WhenOtherNodeOrRenewedCertificate_ShouldAcceptWithoutHostCheck),
            ("ChainsToPinnedCa_WhenIntermediatePresentedByServer_ShouldReachPinnedRoot", ChainsToPinnedCa_WhenIntermediatePresentedByServer_ShouldReachPinnedRoot),
            ("ChainsToPinnedCa_WhenSignedByAnotherCa_ShouldRefuse", ChainsToPinnedCa_WhenSignedByAnotherCa_ShouldRefuse),
            ("Validate_WhenCaPemUnreadable_ShouldRefuseEverything", Validate_WhenCaPemUnreadable_ShouldRefuseEverything),
            ("ChainsToPinnedCa_WhenNodeSignedByPinnedCa_ShouldAccept", ChainsToPinnedCa_WhenNodeSignedByPinnedCa_ShouldAccept),
            ("ChainsToPinnedCa_WhenSelfSignedCertificate_ShouldRefuse", ChainsToPinnedCa_WhenSelfSignedCertificate_ShouldRefuse),
            ("ChainsToPinnedCa_WhenNodeCertificateExpired_ShouldRefuse", ChainsToPinnedCa_WhenNodeCertificateExpired_ShouldRefuse),
            ("ChainsToPinnedCa_WhenNothingPinned_ShouldRefuse", ChainsToPinnedCa_WhenNothingPinned_ShouldRefuse),
            ("PinnedCas_WhenNoCa_ShouldBeNullSoOtherModesApply", PinnedCas_WhenNoCa_ShouldBeNullSoOtherModesApply),
            ("Validate_WhenStandardCheckPassesDespitePin_ShouldCapturePubliclyTrusted", Validate_WhenStandardCheckPassesDespitePin_ShouldCapturePubliclyTrusted),
            ("Validate_WhenSelfSignedOutsideSystemStore_ShouldNotCapturePubliclyTrusted", Validate_WhenSelfSignedOutsideSystemStore_ShouldNotCapturePubliclyTrusted),
            ("Validate_WhenNameMismatch_ShouldNotCapturePubliclyTrusted", Validate_WhenNameMismatch_ShouldNotCapturePubliclyTrusted));

        // Renewed Let's Encrypt: the pinned fingerprint no longer matches (refusal), but standard verification passes → recognized.
        void Validate_WhenStandardCheckPassesDespitePin_ShouldCapturePubliclyTrusted()
        {
            using var ca = TestCertificates.Authority();
            using var node = TestCertificates.Node(ca, "pve1.example.test");
            var connection = Connection(null) with { TlsFingerprint = string.Join(':', Enumerable.Repeat("00", 32)) };
            var capture = new CertificateCapture();

            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxHttpHandlerFactory.Validate(connection, node, SslPolicyErrors.None, capture), Is.False, "empreinte différente : refusé");
                Assert.That(capture.PubliclyTrusted, Is.True);
                Assert.That(CertificateCapture.IsPubliclyTrusted(SslPolicyErrors.None), Is.True);
            });
        }

        // Self-signed outside the container's store: the chain built with the system authorities fails.
        void Validate_WhenSelfSignedOutsideSystemStore_ShouldNotCapturePubliclyTrusted()
        {
            using var ca = TestCertificates.Authority();
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            var errors = chain.Build(ca) ? SslPolicyErrors.None : SslPolicyErrors.RemoteCertificateChainErrors;
            var capture = new CertificateCapture();
            ProxmoxHttpHandlerFactory.Validate(Connection(null), ca, errors, capture);

            Assert.Multiple(() =>
            {
                Assert.That(errors, Is.EqualTo(SslPolicyErrors.RemoteCertificateChainErrors));
                Assert.That(capture.PubliclyTrusted, Is.False);
            });
        }

        void Validate_WhenNameMismatch_ShouldNotCapturePubliclyTrusted()
        {
            using var ca = TestCertificates.Authority();
            using var node = TestCertificates.Node(ca, "autre.example.test");
            var capture = new CertificateCapture();
            ProxmoxHttpHandlerFactory.Validate(Connection(null), node, SslPolicyErrors.RemoteCertificateNameMismatch, capture);

            Assert.That(capture.PubliclyTrusted, Is.False);
        }

        void Validate_WhenCaPinned_ShouldIgnoreSystemErrorsFingerprintAndHostname()
        {
            using var ca = TestCertificates.Authority();
            using var node = TestCertificates.Node(ca, "pve1.example.test");
            using var other = TestCertificates.Authority("Autre CA");
            using var impostor = TestCertificates.Node(other, "pve1.example.test");
            // The fingerprint is no longer looked at in CA mode (normalization: the CA replaces it); the system errors neither.
            var connection = Connection(TestCertificates.Pem(ca)) with { TlsFingerprint = string.Join(':', Enumerable.Repeat("00", 32)) };
            var capture = new CertificateCapture();
            const SslPolicyErrors systemErrors = SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch;

            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxHttpHandlerFactory.Validate(connection, node, systemErrors, capture), Is.True);
                Assert.That(capture.Fingerprint, Is.EqualTo(ProxmoxHttpHandlerFactory.Fingerprint(node)), "empreinte relevée quand même");
                Assert.That(ProxmoxHttpHandlerFactory.Validate(connection, impostor, SslPolicyErrors.None, null), Is.False, "autre CA, même si le système l'accepte");
            });
        }

        void ChainsToPinnedCa_WhenOtherNodeOrRenewedCertificate_ShouldAcceptWithoutHostCheck()
        {
            using var ca = TestCertificates.Authority();
            using var otherNode = TestCertificates.Node(ca, "pve3.example.test");
            using var renewed = TestCertificates.Node(ca, "pve1.example.test");

            Assert.Multiple(() =>
            {
                Assert.That(TlsTrust.ChainsToPinnedCa(otherNode, [], Pinned(ca)), Is.True, "un autre nœud du cluster");
                Assert.That(TlsTrust.ChainsToPinnedCa(renewed, [], Pinned(ca)), Is.True, "certificat renouvelé (nouvelle clé)");
            });
        }

        void ChainsToPinnedCa_WhenIntermediatePresentedByServer_ShouldReachPinnedRoot()
        {
            using var root = TestCertificates.Authority("Racine interne");
            using var intermediate = TestCertificates.Intermediate(root);
            using var server = TestCertificates.Node(intermediate, "pbs1.example.test");

            Assert.Multiple(() =>
            {
                Assert.That(TlsTrust.ChainsToPinnedCa(server, [intermediate], Pinned(root)), Is.True, "intermédiaire envoyé par le serveur");
                Assert.That(TlsTrust.ChainsToPinnedCa(server, [], Pinned(root)), Is.False, "chaîne incomplète : rien n'est téléchargé");
            });
        }

        void ChainsToPinnedCa_WhenSignedByAnotherCa_ShouldRefuse()
        {
            using var pinned = TestCertificates.Authority("CA du cluster");
            using var other = TestCertificates.Authority("Proxmox Virtual Environment");
            using var impostor = TestCertificates.Node(other, "pve1.example.test");

            Assert.That(TlsTrust.ChainsToPinnedCa(impostor, [], Pinned(pinned)), Is.False);
        }

        void Validate_WhenCaPemUnreadable_ShouldRefuseEverything()
        {
            using var ca = TestCertificates.Authority();
            using var node = TestCertificates.Node(ca);

            Assert.That(ProxmoxHttpHandlerFactory.Validate(Connection("-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----"), node,
                SslPolicyErrors.None, null), Is.False);
        }

        void ChainsToPinnedCa_WhenNodeSignedByPinnedCa_ShouldAccept()
        {
            using var ca = TestCertificates.Authority();
            using var node = TestCertificates.Node(ca, "pve1.example.test");

            Assert.That(TlsTrust.ChainsToPinnedCa(node, [], Pinned(ca)), Is.True);
        }

        void ChainsToPinnedCa_WhenSelfSignedCertificate_ShouldRefuse()
        {
            using var ca = TestCertificates.Authority();
            using var selfSigned = TestCertificates.SelfSignedLeaf();

            Assert.That(TlsTrust.ChainsToPinnedCa(selfSigned, [], Pinned(ca)), Is.False);
        }

        void ChainsToPinnedCa_WhenNodeCertificateExpired_ShouldRefuse()
        {
            using var ca = TestCertificates.Authority();
            using var expired = TestCertificates.Node(ca, notBefore: DateTimeOffset.UtcNow.AddDays(-60), notAfter: DateTimeOffset.UtcNow.AddDays(-1));

            Assert.That(TlsTrust.ChainsToPinnedCa(expired, [], Pinned(ca)), Is.False);
        }

        void ChainsToPinnedCa_WhenNothingPinned_ShouldRefuse()
        {
            using var ca = TestCertificates.Authority();
            using var node = TestCertificates.Node(ca);

            Assert.That(TlsTrust.ChainsToPinnedCa(node, [], []), Is.False);
        }

        void PinnedCas_WhenNoCa_ShouldBeNullSoOtherModesApply() =>
            Assert.That(ProxmoxHttpHandlerFactory.PinnedCas(Connection(null)), Is.Null);
    }

    private static X509Certificate2Collection Pinned(params X509Certificate2[] authorities) => [.. authorities];

    private static ProxmoxConnection Connection(string? caPem) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", ApiUrl = "https://10.0.0.11:8006", TokenId = "a@pve!b", TokenSecret = "s", VerifyTls = true,
        TlsCaCertificate = caPem
    };
}
