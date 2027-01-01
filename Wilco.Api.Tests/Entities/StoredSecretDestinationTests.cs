using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Entities;

/// <summary>The saved secret of a token only goes to the saved destination (URL, fallback URL, TLS policy).</summary>
[TestFixture]
public sealed class StoredSecretDestinationTests
{
    private const string Fingerprint = "AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99";

    private static readonly DatacenterDto _Saved = new()
    {
        Id = "dc1", Name = "Paris", ApiUrl = "https://pve1.example.test:8006", TokenId = "manager@pve!wilco", HasTokenSecret = true,
        FallbackUrls = ["https://pve2.example.test:8006"], VerifyTls = true, TlsFingerprint = Fingerprint
    };

    private static DatacenterUpsertRequest Same() => new()
    {
        Name = "Paris renommé", ApiUrl = _Saved.ApiUrl + "/", TokenId = _Saved.TokenId, FallbackUrls = [" https://pve2.example.test:8006 ", ""],
        VerifyTls = true, TlsFingerprint = Fingerprint.ToLowerInvariant().Replace(":", "", StringComparison.Ordinal),
        Protection = DatacenterProtection.Test
    };

    [Test]
    public void StoredSecretDestination_WhenOnlyNameOrProtectionChange_ShouldKeepTheStoredSecret()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.KeepsDestination(_Saved, Same()), Is.True, "URL normalisées, empreinte écrite autrement");
            Assert.That(ProxmoxValidator.StoredSecretDestination(_Saved, Same()), Is.Null);
        });
    }

    [Test]
    public void StoredSecretDestination_WhenDestinationChangesWithoutSecret_ShouldAskForTheSecret()
    {
        DatacenterUpsertRequest[] changed =
        [
            Same() with { ApiUrl = "https://attacker.example.test:8006" },
            Same() with { FallbackUrls = ["https://pve3.example.test:8006"] },
            Same() with { FallbackUrls = ["https://pve2.example.test:8006", "https://pve3.example.test:8006"] },
            Same() with { TlsFingerprint = null },
            Same() with { TlsFingerprint = null, VerifyTls = false },
            Same() with { TlsFingerprint = Fingerprint.Replace("AA", "AB", StringComparison.Ordinal) }
        ];

        Assert.Multiple(() =>
        {
            foreach (var request in changed)
                Assert.That(ProxmoxValidator.StoredSecretDestination(_Saved, request), Is.EqualTo(Messages.Validation_TokenSecretNewDestination), request.ToString());
        });
    }

    [Test]
    public void StoredSecretDestination_WhenSavedWithoutVerification_ShouldKeepTheSecretToAcceptTheFingerprintOnly()
    {
        var unverified = _Saved with { VerifyTls = false, TlsFingerprint = null };

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.StoredSecretDestination(unverified, Same() with { TlsFingerprint = null }), Is.Null, "the test that shows the certificate");
            Assert.That(ProxmoxValidator.StoredSecretDestination(unverified, Same()), Is.Null, "fingerprint accepted");
            Assert.That(ProxmoxValidator.StoredSecretDestination(unverified, Same() with { ApiUrl = "https://pve9.example.test:8006" }),
                Is.EqualTo(Messages.Validation_TokenSecretNewDestination), "another address still asks for the secret");
        });
    }

    [Test]
    public void StoredSecretDestination_WhenSecretTypedOrNewEndpoint_ShouldNotObject()
    {
        var moved = Same() with { ApiUrl = "https://pve9.example.test:8006" };

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.StoredSecretDestination(_Saved, moved with { TokenSecret = "nouveau-secret" }), Is.Null);
            Assert.That(ProxmoxValidator.StoredSecretDestination(null, moved), Is.Null, "création : le secret est exigé ailleurs");
        });
    }

    [Test]
    public void KeepsDestination_WhenPinnedCaChanges_ShouldBeFalse()
    {
        using var ca = TestCertificates.Authority();
        using var other = TestCertificates.Authority("Autre CA");
        var saved = _Saved with { TlsFingerprint = null, TlsCaCertificate = TestCertificates.Pem(ca) };
        var request = Same() with { TlsFingerprint = null, TlsCaCertificate = "\n" + TestCertificates.Pem(ca) };

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.KeepsDestination(saved, request), Is.True, "même CA, PEM réécrit");
            Assert.That(ProxmoxValidator.KeepsDestination(saved, request with { TlsCaCertificate = TestCertificates.Pem(other) }), Is.False);
            Assert.That(ProxmoxValidator.KeepsDestination(saved, request with { TlsCaCertificate = null }), Is.False);
        });
    }
}
