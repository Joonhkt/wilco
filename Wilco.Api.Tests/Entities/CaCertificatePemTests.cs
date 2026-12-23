using Entities.Services;
using Entities.Validation;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Entities;

/// <summary>CA pasted in PEM format: only readable authority certificates pass, never a private key.</summary>
[TestFixture]
public sealed class CaCertificatePemTests
{
    [Test]
    public void Validate_WhenClusterCa_ShouldAccept()
    {
        using var ca = TestCertificates.Authority();

        Assert.Multiple(() =>
        {
            Assert.That(CaCertificatePem.Validate(TestCertificates.Pem(ca)), Is.Null);
            Assert.That(ProxmoxValidator.TlsCaCertificate(TestCertificates.Pem(ca)), Is.Null);
        });
    }

    [Test]
    public void Validate_WhenNodeCertificatePastedInstead_ShouldExplainItIsNotAnAuthority()
    {
        using var ca = TestCertificates.Authority();
        using var node = TestCertificates.Node(ca);

        var error = CaCertificatePem.Validate(TestCertificates.Pem(node));

        Assert.That(error, Does.Contain("n'est pas une autorité").And.Contain("pve-ssl.pem"));
    }

    [Test]
    public void Validate_WhenSelfSignedWithoutCaExtension_ShouldRefuse()
    {
        using var leaf = TestCertificates.SelfSignedLeaf();

        Assert.That(CaCertificatePem.Validate(TestCertificates.Pem(leaf)), Does.Contain("n'est pas une autorité"));
    }

    [Test]
    public void Validate_WhenPrivateKeyPasted_ShouldRefuseWithoutReadingIt()
    {
        using var ca = TestCertificates.Authority();
        const string key = "-----BEGIN PRIVATE KEY-----\nMIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQg\n-----END PRIVATE KEY-----\n";

        Assert.Multiple(() =>
        {
            Assert.That(CaCertificatePem.Validate(key), Does.Contain("clé privée"));
            Assert.That(CaCertificatePem.Validate(TestCertificates.Pem(ca) + key), Does.Contain("clé privée"), "même accompagnée du certificat");
            Assert.That(CaCertificatePem.Normalize(TestCertificates.Pem(ca) + key), Is.Null, "rien n'est gardé");
        });
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("pas un certificat")]
    [TestCase("-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----")]
    public void Validate_WhenNotACertificate_ShouldSayUnreadable(string pem) =>
        Assert.That(CaCertificatePem.Validate(pem), Does.Contain("illisible"));

    [Test]
    public void TlsCaCertificate_WhenEmpty_ShouldBeOptional() => Assert.That(ProxmoxValidator.TlsCaCertificate("  "), Is.Null);

    [Test]
    public void Validate_WhenTooManyCertificates_ShouldRefuse()
    {
        var authorities = Enumerable.Range(0, CaCertificatePem.MaxCertificates + 1).Select(i => TestCertificates.Authority($"CA {i}")).ToArray();
        try
        {
            Assert.That(CaCertificatePem.Validate(TestCertificates.Pem(authorities)), Does.Contain("certificats au plus"));
        }
        finally
        {
            foreach (var authority in authorities)
                authority.Dispose();
        }
    }

    [Test]
    public void Normalize_WhenTextAroundAndRootPlusIntermediate_ShouldKeepCertificatesOnly()
    {
        using var root = TestCertificates.Authority("Racine interne");
        using var intermediate = TestCertificates.Intermediate(root);
        var pasted = "Copié depuis le nœud pve1 :\n" + TestCertificates.Pem(root, intermediate) + "fin\n";

        var normalized = CaCertificatePem.Normalize(pasted)!;

        Assert.Multiple(() =>
        {
            Assert.That(normalized, Does.StartWith("-----BEGIN CERTIFICATE-----"));
            Assert.That(normalized, Does.Not.Contain("Copié").And.Not.Contain("fin\n-"));
            Assert.That(CaCertificatePem.Describe(normalized).Select(c => c.Subject), Is.EqualTo(new[] { root.Subject, intermediate.Subject }));
            Assert.That(CaCertificatePem.Normalize(normalized), Is.EqualTo(normalized), "normaliser deux fois ne change rien");
        });
    }

    [Test]
    public void Describe_ShouldGiveSubjectExpiryAndFingerprint()
    {
        var notAfter = new DateTimeOffset(2036, 5, 12, 10, 0, 0, TimeSpan.Zero);
        using var ca = TestCertificates.Authority("Proxmox Virtual Environment", notAfter);

        var info = CaCertificatePem.Describe(TestCertificates.Pem(ca)).Single();

        Assert.Multiple(() =>
        {
            Assert.That(info.Subject, Does.Contain("CN=Proxmox Virtual Environment"));
            Assert.That(info.NotAfter, Is.EqualTo(notAfter));
            Assert.That(info.Fingerprint, Is.EqualTo(CaCertificatePem.Fingerprint(ca)));
            Assert.That(info.Fingerprint.Split(':'), Has.Length.EqualTo(32));
        });
    }
}
