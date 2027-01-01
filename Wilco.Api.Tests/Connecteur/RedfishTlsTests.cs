using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Tests.Tunnel;
using Wilco.Connecteur;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Redfish over a real TLS handshake: the certificate of the card is judged before the password leaves.</summary>
[TestFixture]
public sealed class RedfishTlsTests
{
    [TestCase(Epingle.Aucune, true, true)]
    [TestCase(Epingle.Aucune, false, false)]
    [TestCase(Epingle.LaBonne, true, true)]
    [TestCase(Epingle.UneAutre, true, false)]
    public async Task GetAsync_WhenTheCardHasAnInternalCertificate_ShouldFollowTheFingerprintAndTheSetting(Epingle epingle, bool interneAccepte, bool attendu)
    {
        await using var carte = new Carte();
        var reglages = Substitute.For<IConnecteurSettings>();
        reglages.GetBoolean(MaterielSettings.AcceptInternalCertificate).Returns(interneAccepte);
        reglages.GetInteger(MaterielSettings.CallSeconds).Returns(10);
        using var client = new HttpClient(RedfishTransport.CreateHandler(allowsLocalAddresses: true), disposeHandler: false);
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(RedfishTransport.ClientName).Returns(client);
        var transport = new RedfishTransport(clients, reglages, TimeProvider.System);
        var racine = new Uri($"https://127.0.0.1:{carte.Port}/redfish/v1");
        var cible = new RedfishCible("pve1", racine, "root", MotDePasseCarte.LuSurLaVm("mdp-carte"),
            epingle switch { Epingle.LaBonne => carte.Empreinte, Epingle.UneAutre => string.Join(':', Enumerable.Repeat("AB", 32)), _ => null });

        RedfishEnvoi? lu = null;
        RedfishException? refus = null;
        try
        {
            lu = await transport.GetAsync(cible, racine, CancellationToken.None);
        }
        catch (RedfishException ex)
        {
            refus = ex;
        }

        Assert.Multiple(() =>
        {
            Assert.That(lu?.Status, Is.EqualTo(attendu ? HttpStatusCode.OK : null), refus?.ToString());
            Assert.That(lu?.Presented, Is.EqualTo(attendu ? carte.Empreinte : null));
            Assert.That(carte.Requetes, Has.Count.EqualTo(attendu ? 1 : 0), "refusée : le mot de passe n'est pas parti");
            Assert.That(refus?.CertificateChanged ?? false, Is.EqualTo(epingle == Epingle.UneAutre));
        });
    }

    public enum Epingle
    {
        Aucune,
        LaBonne,
        UneAutre
    }

    /// <summary>Card on the local loop: self-made certificate, one JSON answer per request, requests kept.</summary>
    private sealed class Carte : IAsyncDisposable
    {
        private readonly TcpListener _Ecoute = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _Fin = new();
        private readonly X509Certificate2 _Certificat;
        private readonly Task _Service;

        public Carte()
        {
            using var ac = CertificatsDeTest.Ac();
            _Certificat = CertificatsDeTest.Emettre(ac, "urn:carte");
            _Ecoute.Start();
            _Service = ServirAsync();
        }

        public int Port => ((IPEndPoint)_Ecoute.LocalEndpoint).Port;

        public string Empreinte => IpmiCertificateRules.Fingerprint(_Certificat.RawData);

        public List<string> Requetes { get; } = [];

        private async Task ServirAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _Ecoute.AcceptTcpClientAsync(_Fin.Token);
                    try
                    {
                        await using var tls = new SslStream(client.GetStream());
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _Certificat }, _Fin.Token);
                        var tampon = new byte[8192];
                        var lus = await tls.ReadAsync(tampon, _Fin.Token);
                        if (lus == 0)
                            continue;
                        Requetes.Add(Encoding.ASCII.GetString(tampon, 0, lus));
                        await tls.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray(), _Fin.Token);
                    }
                    catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
                    {
                        // Handshake refused by the client.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // End of the test.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _Fin.CancelAsync();
            await _Service;
            _Ecoute.Dispose();
            _Certificat.Dispose();
            _Fin.Dispose();
        }
    }
}
