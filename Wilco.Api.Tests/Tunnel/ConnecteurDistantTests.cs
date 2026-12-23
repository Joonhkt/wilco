using System.Text;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Tunnel seen from the core: slow orders, replaced session, unknown outcome never "refused".</summary>
[TestFixture]
public sealed class ConnecteurDistantTests
{
    private static readonly TimeSpan _Limite = TimeSpan.FromSeconds(20);

    private static ConnecteurDistant Distant() => new("prod1", TimeProvider.System, NullLogger<ConnecteurDistant>.Instance);

    private static Ecriture Clone(int? delai) => new(CibleEcriture.Pve, "POST", "nodes/pve1/qemu/100/clone", [], delai);

    private static Resultat Ok(string id) => new(id, StatutResultat.Ok, null, null, null, null, null, 1);

    [Test]
    public async Task ExecuterAsync_WhenConnectorSlowerThanOrderValidity_ShouldWaitForTheWriteDelay()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        var distant = Distant();
        using var fin = new CancellationTokenSource();
        var service = distant.ServirAsync(paire.Coeur, TunnelPaire.Bonjour, fin.Token);
        // Order already expired (validity 0) but a 15 s write: the connector answers at 6 s, beyond the previous 5 s margin.
        var enveloppe = TunnelPaire.Signer(Clone(15), TimeSpan.Zero);

        var envoi = distant.ExecuterAsync(enveloppe, null, CancellationToken.None);
        var recu = await paire.Connecteur.RecevoirAsync(CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(6));
        var id = Correlation.LireNonVerifie(enveloppe)!.Id;
        await paire.Connecteur.EnvoyerAsync(TunnelPaire.TrameResultat(Ok(id)), CancellationToken.None);
        var resultat = await envoi.WaitAsync(_Limite);
        await fin.CancelAsync();

        Assert.Multiple(() =>
        {
            Assert.That(recu?.Type, Is.EqualTo(TypeTrame.Ordre));
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
        });
        await AttendreFinAsync(service);
    }

    [Test]
    public async Task ExecuterAsync_WhenSessionReplacedDuringOrder_ShouldReaskIssueOnNewSession()
    {
        await using var premiere = await TunnelPaire.OuvrirAsync();
        await using var seconde = await TunnelPaire.OuvrirAsync();
        var distant = Distant();
        using var fin = new CancellationTokenSource();
        var serviceA = distant.ServirAsync(premiere.Coeur, TunnelPaire.Bonjour, fin.Token);
        var enveloppe = TunnelPaire.Signer(Clone(30), TimeSpan.FromSeconds(60));
        var id = Correlation.LireNonVerifie(enveloppe)!.Id;

        var envoi = distant.ExecuterAsync(enveloppe, null, CancellationToken.None);
        Assert.That((await premiere.Connecteur.RecevoirAsync(CancellationToken.None))?.Type, Is.EqualTo(TypeTrame.Ordre));
        // The connector answers the closing of the old session, as the host would.
        _ = Task.Run(async () =>
        {
            while (await premiere.Connecteur.RecevoirAsync(CancellationToken.None) is not null)
            {
            }

            await premiere.Connecteur.FermerAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        });
        var serviceB = distant.ServirAsync(seconde.Coeur, TunnelPaire.Bonjour, fin.Token);
        await serviceA.WaitAsync(_Limite);
        using var attente = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var redemande = await seconde.Connecteur.RecevoirAsync(attente.Token);
        await seconde.Connecteur.EnvoyerAsync(TunnelPaire.TrameResultat(Ok(id), TypeTrame.Issue), CancellationToken.None);
        var resultat = await envoi.WaitAsync(_Limite);
        await fin.CancelAsync();

        Assert.Multiple(() =>
        {
            Assert.That(redemande?.Type, Is.EqualTo(TypeTrame.DemandeIssue));
            Assert.That(redemande is { } r ? Encoding.UTF8.GetString(r.Charge.Span) : null, Is.EqualTo(id));
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
            Assert.That(distant.EtatOrdre(id), Is.EqualTo(EtatOrdreEnVol.Termine));
        });
        await AttendreFinAsync(serviceB);
    }

    [Test]
    public async Task ExecuterAsync_WhenReadSent_ShouldNotKeepItsDataInFlight()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        var distant = Distant();
        using var fin = new CancellationTokenSource();
        var service = distant.ServirAsync(paire.Coeur, TunnelPaire.Bonjour, fin.Token);
        var enveloppe = TunnelPaire.Signer(new Lecture("cluster/resources", []), TimeSpan.FromSeconds(60));
        var id = Correlation.LireNonVerifie(enveloppe)!.Id;

        var envoi = distant.ExecuterAsync(enveloppe, null, CancellationToken.None);
        await paire.Connecteur.RecevoirAsync(CancellationToken.None);
        await paire.Connecteur.EnvoyerAsync(TunnelPaire.TrameResultat(Ok(id)), CancellationToken.None);
        var resultat = await envoi.WaitAsync(_Limite);
        await fin.CancelAsync();

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(distant.IssueDe(id), Is.Null, "une lecture n'est pas gardée 15 min");
        });
        await AttendreFinAsync(service);
    }

    [Test]
    public async Task Open_WhenKeyRotatedDuringConnect_ShouldPushTheNewKey()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        var distant = Distant();
        using var fin = new CancellationTokenSource();
        var ancienne = TunnelPaire.Signer(Clone(null), TimeSpan.FromSeconds(60));
        var nouvelle = TunnelPaire.Signer(Clone(1), TimeSpan.FromSeconds(60));
        List<EnveloppeSignee> courantes = [ancienne];
        var pousseeTout = true;

        // Rotation done during the opening: the announcements are already read, the link is not set yet.
        IReadOnlyList<EnveloppeSignee> Annonces()
        {
            IReadOnlyList<EnveloppeSignee> lues = [.. courantes];
            if (courantes.Count == 1)
            {
                courantes.Add(nouvelle);
                pousseeTout = distant.AnnoncerAsync(nouvelle, CancellationToken.None).GetAwaiter().GetResult();
            }
            return lues;
        }

        var service = distant.ServirAsync(paire.Coeur, TunnelPaire.Bonjour, fin.Token, annonces: Annonces);
        var premiere = await paire.Connecteur.RecevoirAsync(CancellationToken.None).WaitAsync(_Limite);
        Trame? seconde;
        try
        {
            seconde = await paire.Connecteur.RecevoirAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (TimeoutException)
        {
            seconde = null;
        }
        await fin.CancelAsync();

        Assert.Multiple(() =>
        {
            Assert.That(pousseeTout, Is.False, "lien pas encore posé au moment de la rotation");
            Assert.That(premiere?.Type, Is.EqualTo(TypeTrame.AnnonceCle));
            Assert.That(seconde?.Type, Is.EqualTo(TypeTrame.AnnonceCle), "la nouvelle clé doit partir une fois le lien posé");
            Assert.That(seconde is null ? null : SerialisationContrat.LireEnveloppe(seconde.Value.Charge.Span), Is.EqualTo(nouvelle));
        });
        await AttendreFinAsync(service);
    }

    [TestCase(15, 15)]
    [TestCase(null, 5)]
    [TestCase(2, 5)]
    public void DelaiExecution_WhenCommandOrWriteCarriesADelay_ShouldWaitAtLeastThatDelay(int? delai, int attendu)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ConnecteurDistant.DelaiExecution(new CommandeNoeud("upgrade", "pve1", [], delai)), Is.EqualTo(TimeSpan.FromSeconds(attendu)));
            Assert.That(ConnecteurDistant.DelaiExecution(Clone(delai)), Is.EqualTo(TimeSpan.FromSeconds(attendu)));
            Assert.That(ConnecteurDistant.DelaiExecution(new OuvrirFlux(NatureFlux.Telechargement, "x", 3, delai)), Is.EqualTo(TimeSpan.FromSeconds(attendu)));
        });
    }

    [TestCase(CodesTunnel.Delai)]
    [TestCase(CodesTunnel.Inconnu)]
    [TestCase(CodesTunnel.IssueInconnue)]
    public void Refus_WhenOutcomeUnknown_ShouldBeAnUnknownOutcomeNotForbidden(string code)
    {
        var refus = EmetteurOrdres.Refus(new Resultat("o1", StatutResultat.Erreur, code, null, null, null, null, 0), Datacenter());

        Assert.Multiple(() =>
        {
            Assert.That(refus.StatusCode, Is.Not.EqualTo(403));
            Assert.That(refus.StatusCode, Is.EqualTo(409));
        });
    }

    [Test]
    public void Refus_WhenResultTooLarge_ShouldBeConnectorUnavailable()
    {
        var refus = EmetteurOrdres.Refus(new Resultat("o1", StatutResultat.Erreur, CodesTunnel.ResultatTropGros, null, null, null, null, 0), Datacenter());

        Assert.That(refus.StatusCode, Is.EqualTo(502));
    }

    [Test]
    public void Refus_WhenAPbsServerIsNotArmed_ShouldNameThePbsServerNotADatacenter()
    {
        var pbs = Datacenter() with { Name = "Sauvegardes 1", Kind = global::Entities.Models.EndpointKind.Pbs };

        var serveur = EmetteurOrdres.Refus(new Resultat("o1", StatutResultat.Erreur, CodesVeto.NonArme, null, null, null, null, 0), pbs);
        var datacenter = EmetteurOrdres.Refus(new Resultat("o1", StatutResultat.Erreur, CodesVeto.NonArme, null, null, null, null, 0), Datacenter());

        Assert.Multiple(() =>
        {
            Assert.That(serveur.Message, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Error_Pbs_Locked, "Sauvegardes 1")));
            Assert.That(serveur.Code, Is.EqualTo(global::Entities.Models.ApiErrorCodes.DatacenterLocked));
            Assert.That(datacenter.Message, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Error_Datacenter_Locked, "Prod 1")));
        });
    }

    [Test]
    public async Task SendAsync_WhenRemoteReadHasATimeout_ShouldCarryItInTheOrder()
    {
        var connecteur = Substitute.For<IConnecteurZone>();
        EnveloppeSignee? envoyee = null;
        connecteur.ExecuterAsync(Arg.Do<EnveloppeSignee>(e => envoyee = e), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>())
            .Returns(c => Ok(Correlation.LireNonVerifie(c.Arg<EnveloppeSignee>())!.Id));
        using var cle = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var emetteur = new EmetteurOrdres("prod1", new SignataireOrdres("k", cle), null!, () => TimeSpan.FromSeconds(60), TimeProvider.System);
        var transport = new TransportDistant(Datacenter(), connecteur, emetteur);

        await transport.SendAsync(HttpMethod.Get, "nodes/pve1/qemu/100/agent/info", null, null, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.That((Correlation.LireNonVerifie(envoyee)?.Corps as Lecture)?.DelaiSecondes, Is.EqualTo(5));
    }

    [Test]
    public void CommandeDistanteSecondes_WhenUpgradeMinutesSet_ShouldBeTheUpgradeDuration()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(MaintenanceSettings.UpgradeMinutes).Returns(60);

        Assert.That(ProxmoxClientFactory.CommandeDistanteSecondes(settings), Is.EqualTo(3600));
    }

    [Test]
    public void CommandeDistanteSecondes_WhenIsoMoveIsLonger_ShouldWaitTheMoveDuration()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(MaintenanceSettings.UpgradeMinutes).Returns(60);
        settings.GetInteger(IsoSettings.MoveMinutes).Returns(120);

        Assert.That(ProxmoxClientFactory.CommandeDistanteSecondes(settings, "iso-move"), Is.EqualTo(7200));
        Assert.That(ProxmoxClientFactory.CommandeDistanteSecondes(settings, "iso-rename"), Is.EqualTo(3600));
    }

    [Test]
    public void Creer_WhenWebSocketsConfigured_ShouldCloseAFrozenPeer()
    {
        var options = OptionsWebSockets.Creer();

        Assert.Multiple(() =>
        {
            Assert.That(options.KeepAliveInterval, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(options.KeepAliveTimeout, Is.GreaterThan(TimeSpan.Zero), "délai infini = pair figé jamais fermé");
        });
    }

    private static DatacenterRecord Datacenter() =>
        new() { Id = "dc1", Name = "Prod 1", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    private static async Task AttendreFinAsync(Task service)
    {
        try
        {
            await service.WaitAsync(_Limite);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
