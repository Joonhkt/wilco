using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class CertificateRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static X509Certificate2 Create(string name, DateTimeOffset notAfter, ECDsa key)
    {
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(_Now.AddDays(-10), notAfter);
    }

    [TestCase(true, true, TlsPinAdvice.VerifyThenPin)]
    [TestCase(true, false, TlsPinAdvice.Pin)]
    [TestCase(false, true, TlsPinAdvice.VerifyThenReplace)]
    [TestCase(false, false, TlsPinAdvice.Replace)]
    public void PinAdvice_WhenCertificatePubliclyTrustedOrNot_ShouldOfferVerifyFirstOnlyWhenTrusted(bool firstPin, bool trusted, TlsPinAdvice expected) =>
        Assert.That(CertificateRules.PinAdvice(firstPin, trusted), Is.EqualTo(expected));

    [TestCase("CN=wilco", "CN=wilco", CertificateOrigin.SelfSigned)]
    [TestCase("CN=wilco", "cn=Wilco ", CertificateOrigin.SelfSigned)]
    [TestCase("CN=wilco", "CN=Let's Encrypt R10", CertificateOrigin.Imported)]
    public void WilcoOrigin_WhenSubjectEqualsIssuer_ShouldBeSelfSignedLikeHealth(string subject, string issuer, CertificateOrigin expected) =>
        Assert.That(CertificateRules.WilcoOrigin(subject, issuer), Is.EqualTo(expected));

    [Test]
    public void RowKey_WhenTwoGatusEndpointsShareANameInTwoGroups_ShouldDiffer()
    {
        var first = new CertificateEntryDto { Group = CertificateGroup.Gatus, Name = "web", Context = "prod" };
        var second = new CertificateEntryDto { Group = CertificateGroup.Gatus, Name = "web", Context = "recette" };
        var datacenter = new CertificateEntryDto { Group = CertificateGroup.Pinned, Name = "pve1", Context = "Datacenter", DatacenterId = "dc1" };
        var ipmi = new CertificateEntryDto { Group = CertificateGroup.Pinned, Name = "pve1", Context = "IPMI", DatacenterId = "dc1", Node = "pve1", Ipmi = true };

        Assert.Multiple(() =>
        {
            Assert.That(CertificateRules.RowKey(first), Is.Not.EqualTo(CertificateRules.RowKey(second)));
            Assert.That(CertificateRules.RowKey(datacenter), Is.Not.EqualTo(CertificateRules.RowKey(ipmi)), "un datacenter et l'IPMI d'un nœud de même nom");
            Assert.That(CertificateRules.RowKey(first), Is.EqualTo(CertificateRules.RowKey(first with { })), "stable d'une lecture à l'autre");
        });
    }

    [Test]
    public void RowKeys_WhenTwoRowsAreIdentical_ShouldStillBeUnique()
    {
        var row = new CertificateEntryDto { Group = CertificateGroup.Gatus, Name = "web", Context = "prod" };

        var keys = CertificateRules.RowKeys([row, row with { }, row with { Name = "api" }]);

        Assert.That(keys, Is.Unique.And.Count.EqualTo(3));
    }

    [TestCase(403, PbsReadFailure.Forbidden)]
    [TestCase(401, PbsReadFailure.TokenRefused)]
    [TestCase(500, PbsReadFailure.ServerError)]
    [TestCase(502, PbsReadFailure.ServerError)]
    [TestCase(null, PbsReadFailure.Transport)]
    [TestCase(404, PbsReadFailure.Transport)]
    public void PbsFailure_WhenStatusKnown_ShouldNameTheCause(int? status, PbsReadFailure expected) =>
        Assert.That(CertificateRules.PbsFailure(status), Is.EqualTo(expected));

    [Test]
    public void PbsFailure_WhenTlsRefused_ShouldNotBeTransport() =>
        Assert.That(CertificateRules.PbsFailure(null, true), Is.EqualTo(PbsReadFailure.Tls));

    [TestCase("(STAGING) Pretend Pear X1", true)]
    [TestCase("(staging) Artificial Apricot R3", true)]
    [TestCase("R10", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void IsStagingIssuer_WhenIssuerNamed_ShouldDetectLetsEncryptTest(string? issuer, bool expected) =>
        Assert.That(CertificateRules.IsStagingIssuer(issuer), Is.EqualTo(expected));

    [TestCase(null, CertificateState.Valid)]
    [TestCase(40, CertificateState.Valid)]
    [TestCase(30, CertificateState.Valid)]
    [TestCase(29, CertificateState.Renew)]
    [TestCase(7, CertificateState.Renew)]
    [TestCase(6, CertificateState.Expiring)]
    [TestCase(-3, CertificateState.Expiring)]
    public void State_WhenDaysLeftGiven_ShouldFollowThresholds(int? days, CertificateState expected) =>
        Assert.That(CertificateRules.State(days, 30, 7), Is.EqualTo(expected));

    /// <summary>MCP: list_certificates returned 4 certificates against 5 on screen, without the interface's one.</summary>
    [Test]
    public void WilcoEntry_WhenTheInterfaceReportedItsCertificate_ShouldListItFirstLikeThePage()
    {
        var now = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var served = new WebCertificateStateDto { SelfSigned = true, Subject = "CN=app", Issuer = "CN=app", NotAfter = now.AddDays(20), Fingerprint = "AA" };
        var entry = CertificateRules.WilcoEntry(served, null, 30, 7, now);

        var text = InfraMcpRules.Certificates(new CertificatesOverviewDto { Entries = [entry] }, 10);

        Assert.Multiple(() =>
        {
            Assert.That((entry.Group, entry.Origin, entry.State, entry.DaysLeft, entry.Context), Is.EqualTo((CertificateGroup.Wilco, CertificateOrigin.SelfSigned,
                CertificateState.Renew, 20, "HTTPS")));
            Assert.That(text, Does.Contain("Interface : ").And.Contain("à renouveler").And.Not.Contain("Renew"));
        });
    }

    [Test]
    public void State_WhenCriticalAboveWarning_ShouldCapCriticalAtWarning() =>
        Assert.That(CertificateRules.State(15, 10, 20), Is.EqualTo(CertificateState.Valid));

    [TestCase(822, "dans 822 jours")]
    [TestCase(1, "dans 1 jour")]
    [TestCase(0, "aujourd'hui")]
    [TestCase(-1, "expiré depuis 1 jour")]
    [TestCase(-5, "expiré depuis 5 jours")]
    public void DaysText_WhenDaysGiven_ShouldSpellTheDeadline(int days, string expected) =>
        Assert.That(CertificateRules.DaysText(days), Is.EqualTo(expected));

    [TestCase("There is no subscription key", "Aucune clé d'abonnement")]
    [TestCase("There is no subscription key.", "Aucune clé d'abonnement")]
    [TestCase("Invalid subscription key", "Invalid subscription key")]
    public void SubscriptionMessage_WhenProxmoxMessage_ShouldTranslateTheKnownOne(string message, string expected) =>
        Assert.That(CertificateRules.SubscriptionMessage(message), Is.EqualTo(expected));

    [TestCase("0:0:0:0:0:0:0:1", "::1")]
    [TestCase("[0:0:0:0:0:0:0:1]", "::1")]
    [TestCase("192.168.1.5", "192.168.1.5")]
    [TestCase("pve1.example.com", "pve1.example.com")]
    public void ShortName_WhenAddressGiven_ShouldWriteItShort(string name, string expected) =>
        Assert.That(CertificateRules.ShortName(name), Is.EqualTo(expected));

    [TestCase("pveproxy-ssl.pem", true, CertificateOrigin.Acme)]
    [TestCase("pveproxy-ssl.pem", false, CertificateOrigin.Imported)]
    [TestCase("pve-ssl.pem", true, CertificateOrigin.SelfSigned)]
    [TestCase(null, false, CertificateOrigin.SelfSigned)]
    public void NodeOrigin_WhenServedFileGiven_ShouldTellOrigin(string? file, bool acme, CertificateOrigin expected) =>
        Assert.That(CertificateRules.NodeOrigin(file, acme), Is.EqualTo(expected));

    [TestCase("https://acme-v02.api.letsencrypt.org/directory", false, true)]
    [TestCase("https://ACME-V02.api.letsencrypt.org/directory/", false, true)]
    [TestCase("https://acme-staging-v02.api.letsencrypt.org/directory", true, true)]
    [TestCase("https://acme-v02.api.letsencrypt.org/directory", true, false)]
    [TestCase("https://acme-staging-v02.api.letsencrypt.org/directory", false, false)]
    [TestCase(null, true, true)]
    [TestCase("", false, true)]
    public void SameAcmeDirectory_WhenCompared_ShouldTellIfTheAccountIsOnTheRequestedDirectory(string? existing, bool staging, bool expected) =>
        Assert.That(CertificateRules.SameAcmeDirectory(existing, CertificateRules.AcmeDirectory(staging)), Is.EqualTo(expected));

    [Test]
    public void CheckPem_WhenKeyMatches_ShouldBeValidWithSubjectAndDays()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Create("pve1.example.com", _Now.AddDays(100), key);
        var check = CertificateRules.CheckPem(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem(), _Now);
        Assert.Multiple(() =>
        {
            Assert.That(check.Valid, Is.True);
            Assert.That(check.Subject, Is.EqualTo("pve1.example.com"));
            Assert.That(check.DaysLeft, Is.EqualTo(100));
            Assert.That(check.Count, Is.EqualTo(1));
            Assert.That(check.Fingerprint, Does.Match("^([0-9A-F]{2}:){31}[0-9A-F]{2}$"));
        });
    }

    [Test]
    public void CheckPem_WhenKeyDiffers_ShouldRefuseWithKeyError()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Create("pve1", _Now.AddDays(100), key);
        Assert.That(CertificateRules.CheckPem(certificate.ExportCertificatePem(), other.ExportPkcs8PrivateKeyPem(), _Now).Error, Is.EqualTo(CertificateRules.ErrorKey));
    }

    [Test]
    public void CheckPem_WhenExpired_ShouldRefuseWithExpiredError()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Create("pve1", _Now.AddDays(-1), key);
        Assert.That(CertificateRules.CheckPem(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem(), _Now).Error, Is.EqualTo(CertificateRules.ErrorExpired));
    }

    [TestCase("", "x", CertificateRules.ErrorEmpty)]
    [TestCase("not a pem", "key", CertificateRules.ErrorUnreadable)]
    public void CheckPem_WhenInputBad_ShouldRefuse(string pem, string key, string expected) =>
        Assert.That(CertificateRules.CheckPem(pem, key, _Now).Error, Is.EqualTo(expected));

    [Test]
    public void CheckPfx_WhenPasswordRightOrWrong_ShouldReadOrRefuse()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Create("wilco.example.com", _Now.AddDays(365), key);
        var pfx = certificate.Export(X509ContentType.Pkcs12, "secret");
        Assert.Multiple(() =>
        {
            Assert.That(CertificateRules.CheckPfx(pfx, "secret", _Now).Valid, Is.True);
            Assert.That(CertificateRules.CheckPfx(pfx, "wrong", _Now).Error, Is.EqualTo(CertificateRules.ErrorUnreadable));
            Assert.That(CertificateRules.CheckPfx([], null, _Now).Error, Is.EqualTo(CertificateRules.ErrorEmpty));
        });
    }

    [Test]
    public void FromPfx_WhenPfxHasKey_ShouldGivePemThatChecksValid()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Create("pve2.example.com", _Now.AddDays(200), key);
        var pem = CertificatePem.FromPfx(certificate.Export(X509ContentType.Pkcs12, "p"), "p");
        Assert.That(pem, Is.Not.Null);
        Assert.That(CertificateRules.CheckPem(pem!.Value.Certificates, pem.Value.Key, _Now).Valid, Is.True);
    }

    [TestCase("default", "ops@example.com", "pve1.example.com", false, "", null)]
    [TestCase("default", "ops@example.com", "pve1.example.com", true, "cloudflare", null)]
    [TestCase("default", "ops@example.com", "pve1.example.com", true, "", "plugin")]
    [TestCase("default", "ops", "pve1.example.com", false, "", "email")]
    [TestCase("default", "ops@example.com", "pve1", false, "", "domain")]
    [TestCase("bad name", "ops@example.com", "pve1.example.com", false, "", "account")]
    public void CheckAcme_WhenRequestGiven_ShouldNameTheWrongField(string account, string email, string domain, bool dns, string api, string? expected) =>
        Assert.That(CertificateRules.CheckAcme(new AcmeActivationRequest { Account = account, Email = email, Domain = domain, Dns = dns, DnsApi = api }),
            Is.EqualTo(expected));

    [Test]
    public void PluginData_WhenLinesMixed_ShouldKeepKeyValueLinesOnly() =>
        Assert.That(CertificateRules.PluginData(" CF_Token=abc \n\nnoise\nCF_Account_ID=1\r\n"), Is.EqualTo("CF_Token=abc\nCF_Account_ID=1"));

    [Test]
    public void AcmeValue_WhenNodeConfigGiven_ShouldReadDomainAndAccount()
    {
        using var config = JsonDocument.Parse("""{"acme":"account=le","acmedomain0":"domain=pve1.example.com,plugin=wilco-pve1"}""");
        Assert.Multiple(() =>
        {
            Assert.That(CertificatesService.AcmeValue(config.RootElement, "acmedomain0", "domain"), Is.EqualTo("pve1.example.com"));
            Assert.That(CertificatesService.AcmeValue(config.RootElement, "acme", "account"), Is.EqualTo("le"));
            Assert.That(CertificatesService.AcmeValue(config.RootElement, "missing", "domain"), Is.Null);
        });
    }

    [Test]
    public void IsSelfSignedWarning_WhenSelfSignedAndStillValid_ShouldNotSayValid()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CertificateRules.IsSelfSignedWarning(CertificateOrigin.SelfSigned, CertificateState.Valid), Is.True);
            Assert.That(CertificateRules.IsSelfSignedWarning(CertificateOrigin.SelfSigned, CertificateState.Expiring), Is.False, "l'échéance prime");
            Assert.That(CertificateRules.IsSelfSignedWarning(CertificateOrigin.Imported, CertificateState.Valid), Is.False);
        });
    }

    private const string Old = "AA:BB:CC";
    private const string Own = "11:22:33";

    [TestCase(Old, Old, Own, Own, true)]
    [TestCase(Old, "aabbcc", "112233", "11:22:33", true)]
    [TestCase(Old, Old, Own, Old, false)]
    [TestCase(Old, Old, Own, "99:88:77", false)]
    [TestCase(Old, Old, Own, null, false)]
    [TestCase(Old, "DD:EE:FF", Own, Own, false)]
    [TestCase(null, Old, Own, Own, false)]
    [TestCase(Old, Old, null, null, false)]
    [TestCase(Old, Old, Old, Old, false)]
    public void ShouldRepin_WhenObservedAfterImport_ShouldAdoptOnlyTheCertificateJustPosted(string? pinned, string? servedBefore, string? posted,
        string? observed, bool expected) =>
        Assert.That(CertificateRules.ShouldRepin(pinned, servedBefore, posted, observed), Is.EqualTo(expected));

    [TestCase(Old, Own, true)]
    [TestCase(Old, "aa:bb:cc", false)]
    [TestCase(Old, null, false)]
    [TestCase(null, Own, false)]
    public void NeedsRepin_WhenPostedCertificateIsKnown_ShouldAskOnlyForADifferentFingerprint(string? servedBefore, string? posted, bool expected) =>
        Assert.That(CertificateRules.NeedsRepin(servedBefore, posted), Is.EqualTo(expected));

    [TestCase("AA:BB:CC", "aa:bb:cc", true)]
    [TestCase("AA:BB:CC", "AA:BB:CD", false)]
    [TestCase(null, null, false)]
    [TestCase("", "", false)]
    public void ServesPin_WhenComparingFingerprints_ShouldIgnoreCaseAndColonsButNeverMatchEmpty(string? pinned, string? served, bool expected) =>
        Assert.That(CertificateRules.ServesPin(pinned, served), Is.EqualTo(expected));

    private const string LongOld = "AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99";
    private const string LongNew = "11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00";

    [Test]
    public void ChangedFingerprint_WhenPresentedDiffers_ShouldReturnPresentedOnlyThen()
    {
        Assert.That(CertificateRules.ChangedFingerprint(LongOld, LongNew.ToLowerInvariant()), Is.EqualTo(LongNew));
        Assert.That(CertificateRules.ChangedFingerprint(LongOld, LongOld.Replace(":", "", StringComparison.Ordinal)), Is.Null);
        Assert.That(CertificateRules.ChangedFingerprint(LongOld, null), Is.Null);
        Assert.That(CertificateRules.ChangedFingerprint(null, LongNew), Is.Null);
    }

    [Test]
    public void CanAcceptFingerprint_WhenPinStillShownAndObservedMatchesConfirmed_ShouldAllow() =>
        Assert.That(CertificateRules.CanAcceptFingerprint(LongOld, LongOld, LongNew, LongNew.ToLowerInvariant()), Is.True);

    [TestCase(LongNew, LongOld, LongNew, LongNew, TestName = "CanAcceptFingerprint_WhenPinChangedSinceShown_ShouldRefuse")]
    [TestCase(LongOld, LongOld, LongNew, LongOld, TestName = "CanAcceptFingerprint_WhenObservedIsStillOld_ShouldRefuse")]
    [TestCase(LongOld, LongOld, LongNew, null, TestName = "CanAcceptFingerprint_WhenNothingObserved_ShouldRefuse")]
    [TestCase(LongOld, LongOld, LongOld, LongOld, TestName = "CanAcceptFingerprint_WhenConfirmedEqualsPin_ShouldRefuse")]
    [TestCase(LongOld, LongOld, "pas une empreinte", "pas une empreinte", TestName = "CanAcceptFingerprint_WhenConfirmedIsInvalid_ShouldRefuse")]
    [TestCase(null, null, LongNew, LongNew, TestName = "CanAcceptFingerprint_WhenNothingPinned_ShouldRefuse")]
    public void CanAcceptFingerprint_WhenAnyCheckFails_ShouldRefuse(string? pinned, string? shownOld, string? confirmed, string? observed) =>
        Assert.That(CertificateRules.CanAcceptFingerprint(pinned, shownOld, confirmed, observed), Is.False);
}

[TestFixture]
public sealed class ArmingLinkRulesTests
{
    private static readonly byte[] _Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void Verify_WhenSameRequestAnswerPersonBeforeExpiry_ShouldAccept() =>
        Assert.That(Wilco.Api.Services.ArmingLinkRules.Verify(_Key, Wilco.Api.Services.ArmingLinkRules.Sign(_Key, 7, "dc", true, "alice", _Now.AddMinutes(10)),
            7, "dc", true, "alice", _Now), Is.True);

    [TestCase(8, "dc", true, "alice", 0, TestName = "Verify_WhenOtherRequest_ShouldRefuse")]
    [TestCase(7, "dc2", true, "alice", 0, TestName = "Verify_WhenOtherDatacenter_ShouldRefuse")]
    [TestCase(7, "dc", false, "alice", 0, TestName = "Verify_WhenOtherAnswer_ShouldRefuse")]
    [TestCase(7, "dc", true, "bob", 0, TestName = "Verify_WhenOtherPerson_ShouldRefuse")]
    [TestCase(7, "dc", true, "alice", 11, TestName = "Verify_WhenExpired_ShouldRefuse")]
    public void Verify_WhenAnyBindingDiffers_ShouldRefuse(long id, string dc, bool grant, string person, int minutesLater) =>
        Assert.That(Wilco.Api.Services.ArmingLinkRules.Verify(_Key, Wilco.Api.Services.ArmingLinkRules.Sign(_Key, 7, "dc", true, "alice", _Now.AddMinutes(10)),
            id, dc, grant, person, _Now.AddMinutes(minutesLater)), Is.False);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("abc")]
    [TestCase("9999999999.forged")]
    public void Verify_WhenLinkMalformedOrForged_ShouldRefuse(string? link) =>
        Assert.That(Wilco.Api.Services.ArmingLinkRules.Verify(_Key, link, 7, "dc", true, "alice", _Now), Is.False);
}
