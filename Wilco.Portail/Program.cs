using System.Net.WebSockets;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Wilco.Contrats;
using Wilco.Portail;

// Client portal (DMZ): two listeners. 7424 in mTLS for /sync (the core connects to it); the client screens in plain HTTPS on their
// port (8443 by default, published as 443 by the compose), only if a screens certificate is given.
var builder = WebApplication.CreateSlimBuilder(args);
var config = builder.Configuration.GetSection("Portail");
// Core fingerprint(s): in configuration, and/or in a reloaded file (EmpreintesCoeurFichier, stored by the core's automatic issuance).
var empreintes = new SourceEmpreintes(
    (config["Sync:EmpreintesCoeur"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    config["Sync:EmpreintesCoeurFichier"]);
var port = int.TryParse(config["Sync:Port"], out var p) ? p : RegleSync.Port;
var certificat = config["Sync:Certificat"] ?? throw new InvalidOperationException("Portail:Sync:Certificat (PEM) manquant.");
var cle = config["Sync:Cle"] ?? throw new InvalidOperationException("Portail:Sync:Cle (PEM) manquant.");
if (!empreintes.Possible)
    throw new InvalidOperationException("Portail:Sync:EmpreintesCoeur (ou EmpreintesCoeurFichier) manquant : aucun cœur ne pourrait se connecter.");
var certificatLien = new CertificatRechargeable(certificat, cle);

var reglages = ReglagesPortail.Lire(config);
var certificatEcrans = config["Ecrans:Certificat"];
var cleEcrans = config["Ecrans:Cle"];
var avecEcrans = !string.IsNullOrWhiteSpace(certificatEcrans);
if (avecEcrans && (string.IsNullOrWhiteSpace(cleEcrans) || reglages.PortEcrans == port))
    throw new InvalidOperationException("Portail:Ecrans:Cle (PEM) manquante, ou port des écrans identique à celui du lien /sync.");
// Unreadable screens certificate: the screens stay off, the /sync link carries on (no restart loop of the whole portal).
var chargementEcrans = avecEcrans ? ChargeurEcrans.Charger(certificatEcrans!, cleEcrans!) : null;
var certificatEcransCharge = chargementEcrans?.Certificat;
if (avecEcrans && certificatEcransCharge is null)
{
    avecEcrans = false;
    Console.Error.WriteLine($"Portail : certificat des écrans illisible ({chargementEcrans!.Erreur}), écrans éteints, lien /sync actif.");
}

// Login: the client directory as soon as the core has pushed it; otherwise the demo if it is allowed, otherwise a "not available yet"
// screen. Unknown mode: screens off, /sync link active.
if (avecEcrans && reglages.ModeIdentite is not (ReglagesPortail.ModeDemo or ReglagesPortail.ModeAnnuaire))
{
    avecEcrans = false;
    Console.Error.WriteLine("Portail : Portail:Identite:Mode inconnu (« demo » ou « externalid »), écrans éteints, lien /sync actif.");
}

builder.WebHost.ConfigureKestrel(kestrel =>
{
    KestrelPortail.Durcir(kestrel);
    kestrel.ListenAnyIP(port, ecoute => ecoute.UseHttps(https =>
    {
        https.ServerCertificateSelector = (_, _) => certificatLien.Courant();
        https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
        https.ClientCertificateValidation = (cert, _, _) => ControleCertificat.EstCoeur(cert, empreintes.Courantes(), TimeProvider.System.GetUtcNow());
    }));
    if (avecEcrans)
        kestrel.ListenAnyIP(reglages.PortEcrans, ecoute =>
        {
            var parAdresse = new ConnexionsParAdresse(KestrelPortail.ConnexionsParVisiteur, ProxysPortail.Partagee(reglages.ProxysDeConfiance));
            ecoute.Use(suite => connexion => parAdresse.AppliquerAsync(connexion, suite));
            ecoute.UseHttps(https =>
            {
                https.ServerCertificate = certificatEcransCharge;
                https.ServerCertificateChain = chargementEcrans!.Chaine;
            });
        });
});
if (avecEcrans)
    EcransPortail.Ajouter(builder, reglages);
ServicesSync.Ajouter(builder.Services, reglages, config["Donnees"] ?? "/data/portail.db");

var app = builder.Build();
// Frozen peer (network outage without closing): ping/pong detects the dead socket after the timeout, instead of ~15 min of TCP.
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(reglages.KeepAliveSecondes),
    KeepAliveTimeout = TimeSpan.FromSeconds(reglages.KeepAliveTimeoutSecondes),
});
if (avecEcrans)
    EcransPortail.Utiliser(app, reglages, port, verifierPorts: true);
app.Map(RegleSync.Chemin, (HttpContext http, LienSync lien) => lien.AccepterAsync(http, empreintes.Courantes()));
await app.RunAsync();

namespace Wilco.Portail
{
    /// <summary>
    ///     Listening for the core on /sync: a single connection at a time; a new authenticated connection from the core REPLACES the old one
    ///     (a dead socket no longer blocks the link), bounded messages, any malformed message closes the link.
    /// </summary>
    internal sealed class LienSync(ServeurSync serveur, TimeProvider horloge, ReglagesPortail reglages, ILogger<LienSync> journal) : IDisposable
    {
        private readonly ConnexionUnique _Unique = new(TimeSpan.FromSeconds(reglages.RemplacementSecondes));

        public void Dispose() => _Unique.Dispose();

        public async Task AccepterAsync(HttpContext http, IReadOnlyCollection<string> empreintes)
        {
            if (!ControleCertificat.Autorise(http.Request.Path.Value, http.Connection.ClientCertificate, empreintes, horloge.GetUtcNow()))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (!http.WebSockets.IsWebSocketRequest || await _Unique.OccuperAsync(http.RequestAborted) is not { } occupation)
            {
                http.Response.StatusCode = StatusCodes.Status409Conflict;
                return;
            }

            using (occupation)
            {
                try
                {
                    using var socket = await http.WebSockets.AcceptWebSocketAsync();
                    await EchangerAsync(socket, occupation.Remplacee);
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException)
                {
                    journal.LogInformation("Lien /sync fermé ({Raison})", occupation.Remplacee.IsCancellationRequested ? "remplacé par une nouvelle connexion du cœur" : ex.Message);
                }
            }
        }

        private async Task EchangerAsync(WebSocket socket, CancellationToken ct)
        {
            var tampon = new byte[RegleSync.TailleMax];
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var lu = 0;
                ValueWebSocketReceiveResult recu;
                do
                {
                    if (lu == tampon.Length)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "trop gros", ct);
                        return;
                    }

                    recu = await socket.ReceiveAsync(tampon.AsMemory(lu), ct);
                    lu += recu.Count;
                } while (!recu.EndOfMessage && recu.MessageType != WebSocketMessageType.Close);

                if (recu.MessageType == WebSocketMessageType.Close)
                    return;
                if (SerialisationSync.Lire(tampon.AsSpan(0, lu)) is not { } message || serveur.Recevoir(message) is not { } reponse)
                {
                    journal.LogWarning("Lien /sync : message du cœur refusé, lien fermé");
                    await socket.CloseAsync(WebSocketCloseStatus.InvalidPayloadData, "refuse", ct);
                    return;
                }

                await socket.SendAsync(SerialisationSync.Ecrire(reponse), WebSocketMessageType.Binary, true, ct);
            }
        }
    }
}
