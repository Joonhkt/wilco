using System.Net.WebSockets;
using System.Text;
using Entities.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Tunnel channels: credit-based flow control, WebSocket over a channel, exact form of the flow targets.</summary>
[TestFixture]
public sealed class FluxCanauxTests
{
    private static (MultiplexeurFlux Coeur, MultiplexeurFlux Connecteur, List<Trame> Vues) Paire(int fenetre = 4)
    {
        MultiplexeurFlux? coeur = null;
        MultiplexeurFlux? connecteur = null;
        var vues = new List<Trame>();
        coeur = new MultiplexeurFlux((t, _) =>
        {
            lock (vues)
                vues.Add(t);
            connecteur!.Recevoir(t);
            return Task.CompletedTask;
        }, fenetre);
        connecteur = new MultiplexeurFlux((t, _) =>
        {
            coeur.Recevoir(t);
            return Task.CompletedTask;
        }, fenetre);
        return (coeur, connecteur, vues);
    }

    private static int Donnees(List<Trame> vues)
    {
        lock (vues)
            return vues.Count(t => t.Type == TypeTrame.Donnees);
    }

    [Test]
    public async Task EnvoyerAsync_WhenReceiverIsSlow_ShouldNeverExceedTheCreditWindow()
    {
        var (coeur, connecteur, vues) = Paire(fenetre: 3);
        var emetteur = coeur.Ouvrir(7);
        var recepteur = connecteur.Ouvrir(7);

        var envoi = Task.Run(async () =>
        {
            for (var i = 0; i < 20; i++)
                await emetteur.EnvoyerAsync(new byte[] { (byte)i }, false, false, CancellationToken.None);
        });
        var limite = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < limite && Donnees(vues) < 3)
            await Task.Delay(5);
        int enVolSansLecture;
        lock (vues)
            enVolSansLecture = vues.Count(t => t.Type == TypeTrame.Donnees);
        var recus = new List<byte>();
        for (var i = 0; i < 20; i++)
            recus.Add((await recepteur.RecevoirAsync(CancellationToken.None))!.Value.Octets.Span[0]);
        await envoi.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(enVolSansLecture, Is.EqualTo(3), "l'émetteur s'arrête à la fenêtre tant que le récepteur ne lit pas");
            Assert.That(recus, Is.EqualTo(Enumerable.Range(0, 20).Select(i => (byte)i)));
        });
    }

    [Test]
    public async Task RecevoirDonnees_WhenPeerExceedsItsWindow_ShouldCloseTheChannel()
    {
        var envoyees = new List<Trame>();
        var mux = new MultiplexeurFlux((t, _) =>
        {
            envoyees.Add(t);
            return Task.CompletedTask;
        }, fenetre: 2);
        var canal = mux.Ouvrir(9);

        for (var i = 0; i < 3; i++)
            mux.Recevoir(new Trame(9, TypeTrame.Donnees, new byte[] { 0, 1 }));
        var limite = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < limite && !(canal.Ferme && envoyees.Any(t => t.Type == TypeTrame.Fermer)))
            await Task.Delay(5);

        Assert.Multiple(() =>
        {
            Assert.That(canal.Ferme, Is.True);
            Assert.That(envoyees.Any(t => t.Type == TypeTrame.Fermer), Is.True, "le pair est prévenu");
        });
    }

    [Test]
    public void Ouvrir_WhenChannelZeroTakenOrTooMany_ShouldRefuse()
    {
        var mux = new MultiplexeurFlux((_, _) => Task.CompletedTask, maxCanaux: 2);
        mux.Ouvrir(1);

        Assert.Multiple(() =>
        {
            Assert.That(() => mux.Ouvrir(0), Throws.InvalidOperationException, "le canal 0 est celui des ordres");
            Assert.That(() => mux.Ouvrir(1), Throws.InvalidOperationException, "déjà pris");
        });
        mux.Ouvrir(2);
        Assert.That(() => mux.Ouvrir(3), Throws.InvalidOperationException, "plafond");
    }

    [Test]
    public async Task PomperAsync_WhenTheSignatureEnds_ShouldTellTheCoreWhy()
    {
        var (coeur, connecteur, _) = Paire();
        using var cote = new WebSocketCanal(coeur.Ouvrir(7));
        using var signed = new SocketSigne(new SilentSocket(), DateTimeOffset.UtcNow, TimeProvider.System);

        await PompeFlux.PomperAsync(signed, connecteur.Ouvrir(7), CancellationToken.None);
        var recu = await cote.ReceiveAsync(new ArraySegment<byte>(new byte[16]), CancellationToken.None);

        Assert.That((recu.MessageType, recu.CloseStatusDescription), Is.EqualTo((WebSocketMessageType.Close, WebSocketRelay.SignatureEndedReason)));
    }

    [Test]
    public async Task FermerTous_WhenTunnelCut_ShouldTellReadersAndWritersWhy()
    {
        var (coeur, _, _) = Paire();
        var canal = coeur.Ouvrir(5);
        var lecture = canal.RecevoirAsync(CancellationToken.None).AsTask();

        coeur.FermerTous("Connecteur coupé");

        Assert.Multiple(async () =>
        {
            Assert.That(await lecture, Is.Null);
            Assert.That(canal.MessageFermeture, Is.EqualTo("Connecteur coupé"));
            Assert.That(async () => await canal.EnvoyerAsync(new byte[1], false, false, CancellationToken.None), Throws.InstanceOf<IOException>());
            Assert.That(coeur.Nombre, Is.Zero, "un canal fermé est retiré");
        });
    }

    [Test]
    public async Task ReceiveAsync_WhenMessagesCrossTheChannel_ShouldKeepTypeAndBoundariesAndChunkBigOnes()
    {
        var (coeur, connecteur, _) = Paire(fenetre: 64);
        using var socket = new WebSocketCanal(coeur.Ouvrir(3));
        var autre = connecteur.Ouvrir(3);
        var gros = Enumerable.Range(0, CanalFlux.TailleSegment * 2 + 100).Select(i => (byte)i).ToArray();

        await socket.SendAsync(Encoding.UTF8.GetBytes("bonjour"), WebSocketMessageType.Text, true, CancellationToken.None);
        await socket.SendAsync(gros, WebSocketMessageType.Binary, true, CancellationToken.None);
        var premier = await autre.RecevoirAsync(CancellationToken.None);
        var morceaux = new List<SegmentFlux>();
        while (morceaux.Count == 0 || !morceaux[^1].Fin)
            morceaux.Add((await autre.RecevoirAsync(CancellationToken.None))!.Value);

        Assert.Multiple(() =>
        {
            Assert.That(premier!.Value.Texte && premier.Value.Fin, Is.True);
            Assert.That(Encoding.UTF8.GetString(premier.Value.Octets.Span), Is.EqualTo("bonjour"));
            Assert.That(morceaux, Has.Count.EqualTo(3), "coupé en trames de la taille d'un segment");
            Assert.That(morceaux.Take(2).All(m => !m.Fin && !m.Texte), Is.True);
            Assert.That(morceaux.SelectMany(m => m.Octets.ToArray()).ToArray(), Is.EqualTo(gros));
        });

        await autre.EnvoyerAsync(Encoding.UTF8.GetBytes("salut"), true, true, CancellationToken.None);
        var tampon = new byte[3];
        var a = await socket.ReceiveAsync(tampon.AsMemory(), CancellationToken.None);
        var b = await socket.ReceiveAsync(tampon.AsMemory(), CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That((a.Count, a.EndOfMessage, a.MessageType), Is.EqualTo((3, false, WebSocketMessageType.Text)), "tampon plus petit que le message");
            Assert.That((b.Count, b.EndOfMessage), Is.EqualTo((2, true)));
        });
    }

    [Test]
    public async Task ReceiveAsync_WhenPeerClosesWithMessage_ShouldReturnCloseWithDescriptionAndStateCloseReceived()
    {
        var (coeur, connecteur, _) = Paire();
        using var socket = new WebSocketCanal(coeur.Ouvrir(4));
        await connecteur.Ouvrir(4).FermerAsync("Proxmox a fermé");

        var resultat = await socket.ReceiveAsync(new byte[10].AsMemory(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            Assert.That(socket.CloseStatusDescription, Is.EqualTo("Proxmox a fermé"));
            Assert.That(socket.State, Is.EqualTo(WebSocketState.CloseReceived));
        });
    }

    [Test]
    public async Task Lecture_WhenSenderEndsNormallyOrWithMessage_ShouldEndOrFail()
    {
        var (coeur, connecteur, _) = Paire();
        await using var sortie = new CanalEcritureStream(coeur.Ouvrir(1));
        await using var lecture = new CanalLectureStream(connecteur.Ouvrir(1));
        await sortie.WriteAsync(new byte[CanalFlux.TailleSegment + 10].AsMemory());
        await sortie.TerminerAsync();
        using var tout = new MemoryStream();

        await lecture.CopyToAsync(tout);

        Assert.That(tout.Length, Is.EqualTo(CanalFlux.TailleSegment + 10), "fin normale = fin de fichier");

        await using var interrompu = new CanalLectureStream(connecteur.Ouvrir(2));
        await coeur.Ouvrir(2).FermerAsync("Envoi interrompu");
        Assert.That(async () => await interrompu.ReadAsync(new byte[1].AsMemory()), Throws.InstanceOf<IOException>().With.Message.Contains("Envoi interrompu"));
    }

    [TestCase(NatureFlux.Vnc, "nodes/pve1/qemu/100/vncwebsocket?port=5900&vncticket=PVEVNC%3AAB%2B", true)]
    [TestCase(NatureFlux.Terminal, "nodes/pve-2.lab/lxc/204/vncwebsocket?port=5901&vncticket=x", true)]
    [TestCase(NatureFlux.Shell, "nodes/pve1/vncwebsocket?port=5900&vncticket=PVEVNC%3AAB", true)]
    [TestCase(NatureFlux.Shell, "nodes/pve1/qemu/100/vncwebsocket?port=5900&vncticket=x", false)]
    [TestCase(NatureFlux.Vnc, "nodes/pve1/vncwebsocket?port=5900&vncticket=x", false)]
    [TestCase(NatureFlux.Vnc, "nodes/../qemu/100/vncwebsocket?port=5900&vncticket=x", false)]
    [TestCase(NatureFlux.Vnc, "nodes/pve1/qemu/100/vncwebsocket?port=5900&vncticket=x&cmd=id", false)]
    [TestCase(NatureFlux.Vnc, "nodes/pve1/qemu/100/status/stop", false)]
    [TestCase(NatureFlux.Vnc, "/nodes/pve1/qemu/100/vncwebsocket?port=5900&vncticket=x", false)]
    [TestCase(NatureFlux.Envoi, "nodes/pve1/storage/local/upload", false)]
    [TestCase(NatureFlux.Telechargement, "nodes/pve1/storage/pbs/file-restore/download?volume=v&filepath=ZXRj&tar=0", true)]
    [TestCase(NatureFlux.Telechargement, "nodes/pve1/storage/pbs/content", false)]
    [TestCase(NatureFlux.Telechargement, "nodes/pve1/qemu/100/agent/exec", false)]
    [TestCase(NatureFlux.Telechargement, "nodes/../storage/pbs/file-restore/download", false)]
    public void Valide_WhenTargetIsNotTheExactShapeOfTheNature_ShouldRefuse(NatureFlux nature, string cible, bool attendu)
    {
        Assert.That(ReglesFlux.Valide(new OuvrirFlux(nature, cible)), Is.EqualTo(attendu));
    }

    [Test]
    public void ToString_WhenOrderCarriesATicket_ShouldNeverShowIt()
    {
        var texte = new OuvrirFlux(NatureFlux.Vnc, "nodes/pve1/qemu/100/vncwebsocket?port=5900&vncticket=SECRET-TICKET", 4).ToString();

        Assert.That(texte, Does.Not.Contain("SECRET-TICKET").And.Contain("vncwebsocket"));
    }
}
