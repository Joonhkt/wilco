using Entities.Models;
using Entities.Validation;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Entities;

/// <summary>Fallback URLs: 4 at most, valid, without duplicates, same protocol as the main one; full validation of the form.</summary>
[TestFixture]
public sealed class FallbackUrlsValidatorTests
{
    private const string Primary = "https://pve1.example.local:8006";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Datacenter_WhenFallbackOrCaInvalid_ShouldRefuseTheForm", Datacenter_WhenFallbackOrCaInvalid_ShouldRefuseTheForm),
            ("FallbackUrls_WhenNoneOrBlankLines_ShouldAccept", FallbackUrls_WhenNoneOrBlankLines_ShouldAccept),
            ("FallbackUrls_WhenMoreThanFour_ShouldRefuse", FallbackUrls_WhenMoreThanFour_ShouldRefuse),
            ("NormalizeFallbackUrls_ShouldTrimDropBlanksAndKeepOrder", NormalizeFallbackUrls_ShouldTrimDropBlanksAndKeepOrder),
            ("FallbackUrls_WhenOtherNodesOfSameScheme_ShouldAccept", FallbackUrls_WhenOtherNodesOfSameScheme_ShouldAccept),
            ("""FallbackUrls_WhenInvalid_ShouldNameTheUrl ("pve2:8006")""", () => FallbackUrls_WhenInvalid_ShouldNameTheUrl("pve2:8006")),
            ("""FallbackUrls_WhenInvalid_ShouldNameTheUrl ("https://pve2:8006/api2/json")""", () => FallbackUrls_WhenInvalid_ShouldNameTheUrl("https://pve2:8006/api2/json")),
            ("""FallbackUrls_WhenSameAsPrimary_ShouldRefuse ("https://PVE1.example.local:8006/")""", () => FallbackUrls_WhenSameAsPrimary_ShouldRefuse("https://PVE1.example.local:8006/")),
            ("""FallbackUrls_WhenSameAsPrimary_ShouldRefuse ("https://pve1.example.local:8006")""", () => FallbackUrls_WhenSameAsPrimary_ShouldRefuse("https://pve1.example.local:8006")),
            ("FallbackUrls_WhenDuplicated_ShouldRefuse", FallbackUrls_WhenDuplicated_ShouldRefuse),
            ("FallbackUrls_WhenHttpBehindHttps_ShouldRefuseToSendTokenInClear", FallbackUrls_WhenHttpBehindHttps_ShouldRefuseToSendTokenInClear));

        void Datacenter_WhenFallbackOrCaInvalid_ShouldRefuseTheForm()
        {
            using var ca = TestCertificates.Authority();
            using var node = TestCertificates.Node(ca);
            var valid = new DatacenterUpsertRequest
            {
                Name = "Paris DC1", ApiUrl = Primary, TokenId = "wilco@pve!wilco", TokenSecret = "s",
                FallbackUrls = ["https://pve2.example.local:8006"], TlsCaCertificate = TestCertificates.Pem(ca)
            };

            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.Datacenter(valid, isCreate: true), Is.Null);
                Assert.That(ProxmoxValidator.Datacenter(valid with { FallbackUrls = [Primary] }, isCreate: true), Does.Contain("double"));
                Assert.That(ProxmoxValidator.Datacenter(valid with { TlsCaCertificate = TestCertificates.Pem(node) }, isCreate: true),
                    Does.Contain("n'est pas une autorité"));
            });
        }

        void FallbackUrls_WhenNoneOrBlankLines_ShouldAccept()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.FallbackUrls(Primary, null), Is.Null);
                Assert.That(ProxmoxValidator.FallbackUrls(Primary, ["", "   "]), Is.Null);
            });
        }

        void FallbackUrls_WhenMoreThanFour_ShouldRefuse()
        {
            var urls = Enumerable.Range(2, ProxmoxValidator.MaxFallbackUrls + 1).Select(i => $"https://pve{i}.example.local:8006").ToList();

            Assert.That(ProxmoxValidator.FallbackUrls(Primary, urls), Does.Contain("4 URL de secours au plus"));
        }

        void NormalizeFallbackUrls_ShouldTrimDropBlanksAndKeepOrder() =>
            Assert.That(ProxmoxValidator.NormalizeFallbackUrls([" https://pve3:8006/ ", "", "https://pve2:8006"]),
                Is.EqualTo(new[] { "https://pve3:8006", "https://pve2:8006" }));

        void FallbackUrls_WhenOtherNodesOfSameScheme_ShouldAccept() =>
            Assert.That(ProxmoxValidator.FallbackUrls(Primary, ["https://pve2.example.local:8006", "https://10.0.0.13:8006/"]), Is.Null);

        void FallbackUrls_WhenInvalid_ShouldNameTheUrl(string url) =>
            Assert.That(ProxmoxValidator.FallbackUrls(Primary, [url]), Does.Contain(url));

        void FallbackUrls_WhenSameAsPrimary_ShouldRefuse(string url) =>
            Assert.That(ProxmoxValidator.FallbackUrls(Primary, [url]), Does.Contain("double"));

        void FallbackUrls_WhenDuplicated_ShouldRefuse() =>
            Assert.That(ProxmoxValidator.FallbackUrls(Primary, ["https://pve2:8006", "https://pve2:8006/"]), Does.Contain("double"));

        void FallbackUrls_WhenHttpBehindHttps_ShouldRefuseToSendTokenInClear() =>
            Assert.That(ProxmoxValidator.FallbackUrls(Primary, ["http://pve2.example.local:8006"], allowHttp: true), Does.Contain("même protocole"));
    }
}
