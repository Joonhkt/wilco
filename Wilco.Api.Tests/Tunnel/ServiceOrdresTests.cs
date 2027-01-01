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

    // A silent network is a cut like another one: the connector connects again, it does not stop.
    [Test]
    public async Task RecevoirAsync_WhenThePeerStaysSilent_ShouldBeACutNotACancellation()
    {
        await using var paire = await TunnelPaire.OuvrirAsync(TimeSpan.FromMilliseconds(200));

        Assert.That(() => paire.Connecteur.RecevoirAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)),
            Throws.InstanceOf<System.Net.WebSockets.WebSocketException>());
    }

    [Test]
    public async Task RecevoirAsync_WhenCancelledByItsCaller_ShouldStayACancellation()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        using var fin = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        Assert.That(() => paire.Connecteur.RecevoirAsync(fin.Token), Throws.InstanceOf<OperationCanceledException>());
    }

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

    // The order ends between the two readings, whichever comes first: its outcome is known, never "unknown order".
    [Test]
    public void IssueConnue_WhenTheOrderEndsBetweenTheTwoReadings_ShouldFindItsOutcome()
    {
        var fini = false;
        var issue = new Resultat("o1", StatutResultat.Ok, null, null, null, null, "UPID:x", 1);

        var (enCours, connue) = ServiceOrdres.IssueConnue(() => Lire(!fini), () => Lire(fini ? issue : null));

        Assert.That(connue ?? (enCours ? issue : null), Is.EqualTo(issue));

        T Lire<T>(T valeur)
        {
            fini = true;
            return valeur;
        }
    }

    // Same number received twice: the end of the refused copy does not make the original look unknown.
    [Test]
    public async Task ServirAsync_WhenADuplicateIsRefusedDuringTheOriginal_ShouldStillSeeTheOriginalRunning()
    {
        await using var paire = await TunnelPaire.OuvrirAsync();
        var libere = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var appels = 0;
        var connecteur = Substitute.For<IConnecteurZone>();
        connecteur.ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>())
            .Returns(async c =>
            {
                if (Interlocked.Increment(ref appels) > 1)
                    return new Resultat("", StatutResultat.Refuse, nameof(CodeRefus.NumeroDejaVu), null, null, null, null, 0);
                await libere.Task;
                return new Resultat(Correlation.LireNonVerifie(c.Arg<EnveloppeSignee>())!.Id, StatutResultat.Ok, null, null, null, null, "UPID:x", 1);
            });
        var service = new ServiceOrdres(connecteur, new JournalOrdres(TimeProvider.System), NullLogger.Instance);
        using var fin = new CancellationTokenSource();
        var sert = service.ServirAsync(paire.Connecteur, fin.Token);
        var enveloppe = TunnelPaire.Signer(Clone(), TimeSpan.FromSeconds(60));
        var id = Correlation.LireNonVerifie(enveloppe)!.Id;
        using var attente = new CancellationTokenSource(_Limite);

        await paire.Coeur.EnvoyerAsync(TunnelPaire.TrameOrdre(enveloppe), CancellationToken.None);
        await paire.Coeur.EnvoyerAsync(TunnelPaire.TrameOrdre(enveloppe), CancellationToken.None);
        var copie = await paire.Coeur.RecevoirAsync(attente.Token);
        await Task.Delay(200);
        await paire.Coeur.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.DemandeIssue, Encoding.UTF8.GetBytes(id)), CancellationToken.None);
        await Task.Delay(200);
        libere.SetResult();
        var suite = await paire.Coeur.RecevoirAsync(attente.Token);
        await fin.CancelAsync();

        Assert.Multiple(() =>
        {
            Assert.That(SerialisationContrat.LireResultat(copie!.Value.Charge.Span)?.Code, Is.EqualTo(nameof(CodeRefus.NumeroDejaVu)));
            Assert.That(SerialisationContrat.LireResultat(suite!.Value.Charge.Span)?.Upid, Is.EqualTo("UPID:x"), "aucune réponse « ordre inconnu » entre les deux");
        });
        await AttendreFinAsync(sert);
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
