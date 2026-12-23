using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Directory over LDAPS: trusting an added authority requires a chain signed up to it, not its mere presence in the chain.</summary>
[TestFixture]
public sealed class DirectoryCertificateWatcherTests
{
    // Forged leaf (Issuer = name of the CA, its own key) + public certificate of the CA sent by a third party.
    [Test]
    public void Validate_WhenTheLeafIsNotSignedByTheTrustedAuthority_ShouldRefuse()
    {
        using var authority = TestCertificates.Authority("PKI interne");
        using var forger = TestCertificates.Authority("PKI interne");
        using var forged = TestCertificates.Node(forger, "dc1.example.test");
        using var chain = Chain(forged, authority);
        var watcher = new DirectoryClient.CertificateWatcher(TestCertificates.Pem(authority));

        Assert.That(watcher.Validate(null, forged, chain, SslPolicyErrors.RemoteCertificateChainErrors), Is.False);
    }

    [Test]
    public void Validate_WhenTheLeafIsSignedByTheTrustedAuthority_ShouldAccept()
    {
        using var authority = TestCertificates.Authority("PKI interne");
        using var leaf = TestCertificates.Node(authority, "dc1.example.test");
        using var chain = Chain(leaf, authority);
        var watcher = new DirectoryClient.CertificateWatcher(TestCertificates.Pem(authority));

        Assert.That(watcher.Validate(null, leaf, chain, SslPolicyErrors.RemoteCertificateChainErrors), Is.True);
    }

    /// <summary>Chain as the TLS callback sees it: built by the system with the certificates sent by the server.</summary>
    private static X509Chain Chain(X509Certificate2 leaf, X509Certificate2 presented)
    {
        var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ExtraStore.Add(X509CertificateLoader.LoadCertificate(presented.RawData));
        try
        {
            chain.Build(leaf);
        }
        catch (CryptographicException)
        {
        }

        return chain;
    }
}
