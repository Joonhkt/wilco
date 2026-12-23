using Wilco.Api.Tunnel;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Api.Tests.Tunnel;

[TestFixture]
public sealed class CertificatsTunnelTests
{
    [Test]
    public void Valider_WhenSignedByPinnedCaAndValid_ShouldAccept()
    {
        using var ac = CertificatsDeTest.Ac();
        using var certificat = CertificatsDeTest.Emettre(ac, "urn:wilco:connecteur:prod1");

        Assert.Multiple(() =>
        {
            Assert.That(CertificatsTunnel.Valider(certificat, ac, DateTimeOffset.UtcNow), Is.True);
            Assert.That(CertificatsTunnel.Identite(certificat), Is.EqualTo(new IdentiteCertificat(RoleCertificat.Connecteur, "prod1")));
        });
    }

    [Test]
    public void Valider_WhenSignedByAnotherCa_ShouldRefuse()
    {
        using var ac = CertificatsDeTest.Ac();
        using var autre = CertificatsDeTest.Ac("AC Wilco test");
        using var certificat = CertificatsDeTest.Emettre(autre, "urn:wilco:connecteur:prod1");

        Assert.That(CertificatsTunnel.Valider(certificat, ac, DateTimeOffset.UtcNow), Is.False, "même nom d'AC, autre clé : refusé");
    }

    [Test]
    public void Valider_WhenExpiredOrNotYetValid_ShouldRefuse()
    {
        using var ac = CertificatsDeTest.Ac();
        using var expire = CertificatsDeTest.Emettre(ac, "urn:wilco:connecteur:prod1", DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddMinutes(-1));
        using var futur = CertificatsDeTest.Emettre(ac, "urn:wilco:connecteur:prod1", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(30));

        Assert.Multiple(() =>
        {
            Assert.That(CertificatsTunnel.Valider(expire, ac, DateTimeOffset.UtcNow), Is.False);
            Assert.That(CertificatsTunnel.Valider(futur, ac, DateTimeOffset.UtcNow), Is.False);
            Assert.That(CertificatsTunnel.Valider(null, ac, DateTimeOffset.UtcNow), Is.False);
        });
    }

    [TestCase("urn:wilco:coeur", RoleCertificat.Coeur, "")]
    [TestCase("urn:wilco:connecteur:prod-2", RoleCertificat.Connecteur, "prod-2")]
    public void Lire_WhenKnownUri_ShouldGiveRoleAndId(string uri, RoleCertificat role, string id)
    {
        Assert.That(CertificatsTunnel.Lire(uri), Is.EqualTo(new IdentiteCertificat(role, id)));
    }

    [TestCase("urn:wilco:portail")]
    [TestCase("urn:wilco:connecteur:")]
    [TestCase("urn:wilco:connecteur:Prod")]
    [TestCase("urn:wilco:connecteur:a:b")]
    public void Lire_WhenUnknownOrMalformedUri_ShouldReturnNull(string uri)
    {
        Assert.That(CertificatsTunnel.Lire(uri), Is.Null);
    }

    [Test]
    public void CheminAutorise_WhenRoleAndPath_ShouldBindCertificateToItsPathOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CertificatsTunnel.CheminAutorise(RoleCertificat.Connecteur, "/tunnel"), Is.True);
            Assert.That(CertificatsTunnel.CheminAutorise(RoleCertificat.Connecteur, "/sync"), Is.False);
            Assert.That(CertificatsTunnel.CheminAutorise(RoleCertificat.Connecteur, "/api/vms"), Is.False);
            Assert.That(CertificatsTunnel.CheminAutorise(RoleCertificat.Coeur, "/sync"), Is.True);
            Assert.That(CertificatsTunnel.CheminAutorise(RoleCertificat.Coeur, "/tunnel"), Is.False);
        });
    }

    [TestCase(0, 1)]
    [TestCase(1, 2)]
    [TestCase(3, 8)]
    [TestCase(5, 32)]
    [TestCase(6, 60)]
    [TestCase(40, 60)]
    public void Apres_WhenFailures_ShouldDoubleFromOneSecondUpToSixty(int echecs, int secondes)
    {
        Assert.That(AttenteReconnexion.Apres(echecs), Is.EqualTo(TimeSpan.FromSeconds(secondes)));
    }

    [Test]
    public void AdressesHttp_WhenUrlsOrPorts_ShouldKeepApiHttpPorts()
    {
        Assert.Multiple(() =>
        {
            Assert.That(EcouteurTunnel.AdressesHttp(null, null), Is.EqualTo(new[] { (false, 8080) }));
            Assert.That(EcouteurTunnel.AdressesHttp(null, "8080;9090"), Is.EqualTo(new[] { (false, 8080), (false, 9090) }));
            Assert.That(EcouteurTunnel.AdressesHttp("http://localhost:5000;https://localhost:5001;http://+:6000", "8080"),
                Is.EqualTo(new[] { (true, 5000), (false, 6000) }));
        });
    }
}
