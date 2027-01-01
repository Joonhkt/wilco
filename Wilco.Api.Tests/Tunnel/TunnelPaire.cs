using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Wilco.Connecteur.Tunnel;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Both ends of an in-memory tunnel (WebSocket over local TCP), without TLS or host: core on one side, connector on the other.</summary>
internal sealed class TunnelPaire : IAsyncDisposable
{
    private static readonly ECDsa _Cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly SignataireOrdres _Signataire = new("coeur-test", _Cle);

    private TunnelPaire(LienTrames coeur, LienTrames connecteur)
    {
        Coeur = coeur;
        Connecteur = connecteur;
    }

    public LienTrames Coeur { get; }

    public LienTrames Connecteur { get; }

    /// <param name="silence">Set: the connector gives up a core that says nothing for this long.</param>
    public static async Task<TunnelPaire> OuvrirAsync(TimeSpan? silence = null)
    {
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        var client = new TcpClient();
        var accepte = ecoute.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
        var serveur = await accepte;
        return new TunnelPaire(
            new LienTrames(WebSocket.CreateFromStream(serveur.GetStream(), new WebSocketCreationOptions { IsServer = true })),
            new LienTrames(WebSocket.CreateFromStream(client.GetStream(), new WebSocketCreationOptions
            {
                IsServer = false, KeepAliveInterval = silence ?? WebSocket.DefaultKeepAliveInterval, KeepAliveTimeout = silence ?? Timeout.InfiniteTimeSpan
            })));
    }

    public static Bonjour Bonjour => new("prod1", [VersionsContrat.Courante], "test", "empreinte", null);

    public static EnveloppeSignee Signer(CorpsOrdre corps, TimeSpan validite)
    {
        var maintenant = DateTimeOffset.UtcNow;
        return _Signataire.Signer(new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant + validite, "prod1", "dc1",
            new Emetteur("oid-1", "jules@exemple.test", NatureEmetteur.Personne, null, null), "portee-1", corps));
    }

    public static Trame TrameOrdre(EnveloppeSignee enveloppe) => new(Trame.CanalOrdres, TypeTrame.Ordre, SerialisationContrat.Ecrire(enveloppe));

    public static Trame TrameResultat(Resultat resultat, TypeTrame type = TypeTrame.Resultat) =>
        new(Trame.CanalOrdres, type, SerialisationContrat.Ecrire(resultat));

    public async ValueTask DisposeAsync()
    {
        await Coeur.DisposeAsync();
        await Connecteur.DisposeAsync();
    }
}
