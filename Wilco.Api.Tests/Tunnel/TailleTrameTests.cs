using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Tunnel;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>A single frame size in both directions, the one the connector announces in its Bonjour.</summary>
[TestFixture]
public sealed class TailleTrameTests
{
    [Test]
    public void TailleConvenue_WhenTheConnectorAnnouncesItsSize_ShouldUseItBothWays() =>
        Assert.That(EcouteurTunnel.TailleConvenue(Trame.TailleMaxDefaut), Is.EqualTo(Trame.TailleMaxDefaut));

    [Test]
    public void TailleConvenue_WhenAnOlderConnectorAnnouncesNothing_ShouldUseTheDefaultItHadHardCoded() =>
        Assert.That(EcouteurTunnel.TailleConvenue(null), Is.EqualTo(Trame.TailleMaxDefaut));

    [Test]
    public void TailleConvenue_WhenTheAnnouncedSizeIsHuge_ShouldStopAtTheCeiling() =>
        Assert.That(EcouteurTunnel.TailleConvenue(int.MaxValue), Is.EqualTo(4 * 1024 * 1024));

    [Test]
    public void TailleConvenue_WhenTheAnnouncedSizeIsTiny_ShouldKeepRoomForASignedOrder() =>
        Assert.That(EcouteurTunnel.TailleConvenue(10), Is.EqualTo(512 * 1024));

    [Test]
    public void LireBonjour_WhenTheConnectorAnnouncesItsFrameSize_ShouldKeepIt()
    {
        var bonjour = new Bonjour("c1", [1], "1.0.0", "ab", null, Trame.TailleMaxDefaut);

        Assert.That(SerialisationContrat.LireBonjour(SerialisationContrat.Ecrire(bonjour))?.TailleMaxTrame, Is.EqualTo(Trame.TailleMaxDefaut));
    }

    [Test]
    public async Task ExecuterAsync_WhenTheOrderIsBiggerThanTheAgreedFrame_ShouldRefuseItWithoutClosingTheLink()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        paire.Coeur.Convenir(2048);
        var distant = new ConnecteurDistant("prod1", TimeProvider.System, NullLogger<ConnecteurDistant>.Instance);
        using var fin = new CancellationTokenSource();
        var service = distant.ServirAsync(paire.Coeur, TunnelPaire.Bonjour, fin.Token);
        var gros = TunnelPaire.Signer(new Ecriture(CibleEcriture.Pve, "POST", "nodes/pve1/qemu/100/config",
            [new ChampFormulaire("description", new string('x', 4096))], null), TimeSpan.FromSeconds(30));

        var resultat = await distant.ExecuterAsync(gros, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Code, Is.EqualTo(CodesTunnel.OrdreTropGros));
            Assert.That(paire.Coeur.Ouvert, Is.True, "lien gardé : aucune reconnexion en boucle");
            Assert.That(distant.EtatOrdre(Correlation.LireNonVerifie(gros)!.Id), Is.Null, "jamais parti");
        });
        await fin.CancelAsync();
        try
        {
            await service.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Test]
    public async Task ExecuterAsync_WhenTheCallerCancelsBeforeTheOrderLeaves_ShouldNotKeepItsWaiter()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        var distant = new ConnecteurDistant("prod1", TimeProvider.System, NullLogger<ConnecteurDistant>.Instance);
        using var fin = new CancellationTokenSource();
        var service = distant.ServirAsync(paire.Coeur, TunnelPaire.Bonjour, fin.Token);
        var ordre = TunnelPaire.Signer(new Ecriture(CibleEcriture.Pve, "POST", "nodes/pve1/qemu/100/config", [new ChampFormulaire("description", "x")], null),
            TimeSpan.FromSeconds(30));
        // The link is in place when the connector serves: awaited before sending.
        for (var essai = 0; essai < 100 && !distant.Connecte; essai++)
            await Task.Delay(20);

        Assert.That(async () => await distant.ExecuterAsync(ordre, null, new CancellationToken(true)), Throws.InstanceOf<OperationCanceledException>());

        Assert.That(distant.AttentesEnCours, Is.Zero, "attente retirée : sinon une par appel annulé, gardée avec son lien");
        await fin.CancelAsync();
        try
        {
            await service.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (OperationCanceledException)
        {
        }
    }
}
