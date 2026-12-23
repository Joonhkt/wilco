using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur.Tunnel;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Tunnel seen from the connector: result too big, reconnection during an order.</summary>
[TestFixture]
public sealed class ServiceOrdresTests
{
    private static readonly TimeSpan _Limite = TimeSpan.FromSeconds(20);

    private static Ecriture Clone() => new(CibleEcriture.Pve, "POST", "nodes/pve1/qemu/100/clone", [], 30);

    [Test]
    public async Task ServirAsync_WhenResultOver1Mio_ShouldReturnResultatTropGros()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        var connecteur = Substitute.For<IConnecteurZone>();
        using var gros = JsonDocument.Parse(JsonSerializer.Serialize(new string('x', Trame.TailleMaxDefaut + 10)));
        var donnees = gros.RootElement.Clone();
        connecteur.ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>())
            .Returns(c => new Resultat(Correlation.LireNonVerifie(c.Arg<EnveloppeSignee>())!.Id, StatutResultat.Ok, null, null, null, donnees, null, 1));
        var service = new ServiceOrdres(connecteur, new JournalOrdres(TimeProvider.System), NullLogger.Instance);
        using var fin = new CancellationTokenSource();
        var sert = service.ServirAsync(paire.Connecteur, fin.Token);
        var enveloppe = TunnelPaire.Signer(new Lecture("cluster/resources", []), TimeSpan.FromSeconds(60));

        await paire.Coeur.EnvoyerAsync(TunnelPaire.TrameOrdre(enveloppe), CancellationToken.None);
        using var attente = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var reponse = await paire.Coeur.RecevoirAsync(attente.Token);
        var resultat = reponse is { } r ? SerialisationContrat.LireResultat(r.Charge.Span) : null;
        await fin.CancelAsync();

        Assert.Multiple(() =>
        {
            Assert.That(resultat?.Ordre, Is.EqualTo(Correlation.LireNonVerifie(enveloppe)!.Id));
            Assert.That(resultat?.Statut, Is.EqualTo(StatutResultat.Erreur));
            Assert.That(resultat?.Code, Is.EqualTo(CodesTunnel.ResultatTropGros));
        });
        await AttendreFinAsync(sert);
    }

    [Test]
    public async Task ServirAsync_WhenLinkDropsWithOrderRunning_ShouldReconnectAtOnceAndDeliverResultOnNewLink()
    {
        await using var premiere = await TunnelPaire.OuvrirAsync();
        await using var seconde = await TunnelPaire.OuvrirAsync();
        var appele = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var libere = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connecteur = Substitute.For<IConnecteurZone>();
        connecteur.ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>())
            .Returns(async c =>
            {
                appele.TrySetResult();
                await libere.Task;
                return new Resultat(Correlation.LireNonVerifie(c.Arg<EnveloppeSignee>())!.Id, StatutResultat.Ok, null, null, null, null, "UPID:x", 1);
            });
        var service = new ServiceOrdres(connecteur, new JournalOrdres(TimeProvider.System), NullLogger.Instance);
        using var fin = new CancellationTokenSource();
        var sertA = service.ServirAsync(premiere.Connecteur, fin.Token);
        var enveloppe = TunnelPaire.Signer(Clone(), TimeSpan.FromSeconds(60));
        var id = Correlation.LireNonVerifie(enveloppe)!.Id;

        await premiere.Coeur.EnvoyerAsync(TunnelPaire.TrameOrdre(enveloppe), CancellationToken.None);
        await appele.Task.WaitAsync(_Limite);
        await premiere.Coeur.FermerAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "coupure", CancellationToken.None);
        // Link cut, order still running: the session returns without waiting for the order (reconnection can follow).
        await sertA.WaitAsync(TimeSpan.FromSeconds(10));
        var sertB = service.ServirAsync(seconde.Connecteur, fin.Token);
        // Asked again during execution: no "unknown order"; the result arrives by itself at the end, on the new link.
        await seconde.Coeur.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.DemandeIssue, Encoding.UTF8.GetBytes(id)), CancellationToken.None);
        await Task.Delay(200);
        libere.SetResult();
        using var attente = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var reponse = await seconde.Coeur.RecevoirAsync(attente.Token);
        var resultat = reponse is { } r ? SerialisationContrat.LireResultat(r.Charge.Span) : null;
        await fin.CancelAsync();

        Assert.Multiple(() =>
        {
            Assert.That(resultat?.Ordre, Is.EqualTo(id));
            Assert.That(resultat?.Statut, Is.EqualTo(StatutResultat.Ok), resultat?.Code);
            Assert.That(resultat?.Upid, Is.EqualTo("UPID:x"));
        });
        await connecteur.Received(1).ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>());
        await AttendreFinAsync(sertB);
    }

    private static async Task AttendreFinAsync(Task service)
    {
        try
        {
            await service.WaitAsync(_Limite);
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException)
        {
        }
    }
}
