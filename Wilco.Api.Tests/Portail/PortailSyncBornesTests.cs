using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Portail;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Portail;

/// <summary>What the core accepts from the portal: age, end of a round, turn of each VM, outcomes kept over a cut, link of the settings only.</summary>
[TestFixture]
public sealed class PortailSyncBornesTests
{
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<GestePortail> _Tous = JugeDemandes.Permis("demarrer,arreter,redemarrer,restaurer");
    private static readonly TimeSpan _Validite = TimeSpan.FromMinutes(10);

    private static DemandePortail Demande(IReadOnlyDictionary<string, CibleClient> carte, DateTimeOffset emise, GestePortail geste = GestePortail.Demarrer,
        Restauration? restauration = null) =>
        new(Guid.NewGuid().ToString("D"), "alpha", carte.Single(c => c.Value.VmId == 101).Key, geste, "jean", emise, restauration);

    /// <summary>Everything accepted is done.</summary>
    private static IExecuteurGestesPortail Docile()
    {
        var executeur = Substitute.For<IExecuteurGestesPortail>();
        executeur.ExecuterAsync(default!, default!, default!, default).ReturnsForAnyArgs((string?)null);
        return executeur;
    }

    private static CoeurSync Coeur(IExecuteurGestesPortail executeur, TimeProvider horloge) => new(executeur, horloge, NullLogger<CoeurSync>.Instance);

    [Test]
    public async Task TraiterAsync_WhenRequestWasIssuedBeforeTheCoreStarted_ShouldRefuseAndAuditIt()
    {
        var executeur = Docile();
        var (_, carte) = VuesPortailTests.Construire();
        var coeur = Coeur(executeur, new ManualTimeProvider(_Maintenant));
        var ancienne = Demande(carte, _Maintenant.AddSeconds(-1));
        var neuve = Demande(carte, _Maintenant);

        var issues = await coeur.TraiterAsync(new DemandesPortail([ancienne, neuve]), carte, _Tous, _Validite, CancellationToken.None);

        Assert.That(issues.Issues, Is.EqualTo(new[]
        {
            new IssueDemande(ancienne.Id, StatutDemande.Refusee, CodesDemande.Expiree), new IssueDemande(neuve.Id, StatutDemande.Acceptee, null),
        }));
        await executeur.Received(1).NoterRefusAsync(ancienne, Arg.Any<CibleClient?>(), CodesDemande.Expiree, Arg.Any<CancellationToken>());
        await executeur.DidNotReceive().ExecuterAsync(ancienne, Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task EchangerAsync_WhenPortalAnswersEachMessageWithARequest_ShouldEndTheRoundAndSendTheRestInTheNextOne()
    {
        var (poussee, carte) = VuesPortailTests.Construire();
        var executeur = Docile();
        var coeur = Coeur(executeur, new ManualTimeProvider(_Maintenant));
        var bavard = true;
        var messages = 0;
        var demandees = new List<string>();
        var rendues = new List<string>();
        var lien = Substitute.For<IPortailSync>();
        lien.EnvoyerAsync(Arg.Any<MessageSync>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            if (c.ArgAt<MessageSync>(0) is IssuesDemandes issues)
                rendues.AddRange(issues.Issues.Select(i => i.Id));
            if (!bavard || ++messages > 200)
                return new DemandesPortail([]);
            var demande = Demande(carte, _Maintenant);
            demandees.Add(demande.Id);
            return new DemandesPortail([demande]);
        });

        await SynchroPortail.EchangerAsync(lien, poussee, carte, coeur, _Tous, _Validite, CancellationToken.None);
        Assert.That(messages, Is.LessThan(20), "the core ends the round");
        bavard = false;
        await SynchroPortail.EchangerAsync(lien, poussee, carte, coeur, _Tous, _Validite, CancellationToken.None);

        Assert.That(rendues, Is.EquivalentTo(demandees), "each request has its outcome");
        await executeur.ReceivedWithAnyArgs(demandees.Count).ExecuterAsync(default!, default!, default!, default);
    }

    [Test]
    public async Task EchangerAsync_WhenTheLinkIsCutBeforeTheOutcomeLeaves_ShouldSendItWithTheNextLink()
    {
        var (poussee, carte) = VuesPortailTests.Construire();
        var executeur = Docile();
        var coeur = Coeur(executeur, new ManualTimeProvider(_Maintenant));
        var demande = Demande(carte, _Maintenant);
        var coupe = Substitute.For<IPortailSync>();
        coupe.EnvoyerAsync(Arg.Any<PousseeVues>(), Arg.Any<CancellationToken>()).Returns(new DemandesPortail([demande]));
        coupe.EnvoyerAsync(Arg.Any<IssuesDemandes>(), Arg.Any<CancellationToken>()).Returns<DemandesPortail>(_ => throw new WebSocketException("cut"));
        var suivant = Substitute.For<IPortailSync>();
        suivant.EnvoyerAsync(Arg.Any<MessageSync>(), Arg.Any<CancellationToken>()).Returns(new DemandesPortail([]));

        await Assert.ThatAsync(() => SynchroPortail.EchangerAsync(coupe, poussee, carte, coeur, _Tous, _Validite, CancellationToken.None), Throws.InstanceOf<WebSocketException>());
        await SynchroPortail.EchangerAsync(suivant, poussee, carte, coeur, _Tous, _Validite, CancellationToken.None);
        await SynchroPortail.EchangerAsync(suivant, poussee, carte, coeur, _Tous, _Validite, CancellationToken.None);

        await suivant.Received(1).EnvoyerAsync(Arg.Is<IssuesDemandes>(m => m.Issues.Single() == new IssueDemande(demande.Id, StatutDemande.Acceptee, null)),
            Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task TraiterAsync_WhenAnInPlaceRestoreIsStillRunning_ShouldKeepTheNextGestureOfThatServerBehindItWithoutHoldingTheRound()
    {
        const string volume = "pbs-nas:backup/vzdump-qemu-101-2026_11_01-02_14_00.vma.zst";
        var (poussee, carte) = VuesPortail.Construire([new ClientPortail(VuesPortailTests.Client("alpha"), [VuesPortailTests.Vm(101, "alpha")],
            [new BackupCopyDto("dc1", 101, _Maintenant.AddDays(-1), 1, "pbs-nas", volume)])
        {
            Creations = new Dictionary<int, GuestCreation> { [101] = new(null, _Maintenant.AddDays(-30)) },
        }], new IdentifiantsOpaques(new byte[32]), _Maintenant);
        var arret = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executeur = Docile();
        executeur.ExecuterAsync(Arg.Is<DemandePortail>(d => d.Geste == GestePortail.Restaurer), Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>())
            .Returns(_ => arret.Task);
        var coeur = Coeur(executeur, new ManualTimeProvider(_Maintenant));
        var sauvegarde = poussee.Vues[0].Serveurs[0].Sauvegardes![0].Id;
        var restauration = Demande(carte, _Maintenant, GestePortail.Restaurer, new Restauration(sauvegarde, ModeRestauration.SurPlace, false, "srv1"));
        var demarrage = Demande(carte, _Maintenant);

        await coeur.TraiterAsync(new DemandesPortail([restauration]), carte, _Tous, _Validite, CancellationToken.None);
        var issues = await coeur.TraiterAsync(new DemandesPortail([demarrage]), carte, _Tous, _Validite, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(issues.Issues, Is.Empty, "its outcome goes out when the action ends");
        await executeur.DidNotReceive().ExecuterAsync(demarrage, Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>());
        arret.SetResult(null);
        var finies = new List<IssueDemande>();
        for (var i = 0; i < 100 && finies.Count < 2; i++, await Task.Delay(20))
            finies.AddRange(coeur.Terminees()?.Issues ?? []);
        Assert.That(finies.Select(f => f.Id), Is.EqualTo(new[] { restauration.Id, demarrage.Id }));
    }

    private static (ExecuteurGestesPortail Executeur, IProxmoxClientFactory Clients, IAuditService Audit) Executeur(ISettingsService reglages, TimeProvider horloge,
        string? pool = "alpha", ClientDto? client = null)
    {
        var inventaire = Substitute.For<IInventoryService>();
        var contexte = new GuestContext(TestData.Datacenter(), VuesPortailTests.Vm(101, pool) with { Type = GuestType.Qemu });
        inventaire.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(contexte);
        inventaire.FindFreshGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(contexte);
        var registre = Substitute.For<IClientRegistry>();
        registre.FindAsync("alpha", Arg.Any<CancellationToken>()).Returns(client ?? VuesPortailTests.Client("alpha"));
        var clients = Substitute.For<IProxmoxClientFactory>();
        var audit = Substitute.For<IAuditService>();
        return (new ExecuteurGestesPortail(inventaire, clients, audit, NullLogger<ExecuteurGestesPortail>.Instance, reglages, horloge, registre), clients, audit);
    }

    private static ISettingsService Reglages(string gestes = "demarrer")
    {
        var reglages = Substitute.For<ISettingsService>();
        reglages.GetText(PortailSettings.AllowedGestures).Returns(gestes);
        reglages.GetInteger(PortailSettings.RequestValidityMinutes).Returns(10);
        return reglages;
    }

    private static IEnumerable<TestCaseData> Moments()
    {
        var client = VuesPortailTests.Client("alpha");
        yield return new TestCaseData("demarrer", 0, "alpha", client, null).SetArgDisplayNames("unchanged");
        yield return new TestCaseData("arreter", 0, "alpha", client, CodesDemande.GesteInterdit).SetArgDisplayNames("gesture turned off");
        yield return new TestCaseData("demarrer", 11, "alpha", client, CodesDemande.Expiree).SetArgDisplayNames("waited too long");
        yield return new TestCaseData("demarrer", 0, "beta", client, CodesDemande.Indisponible).SetArgDisplayNames("vm moved to another pool");
        yield return new TestCaseData("demarrer", 0, null, client, CodesDemande.Indisponible).SetArgDisplayNames("vm without a pool");
        yield return new TestCaseData("demarrer", 0, "alpha", client with { Active = false }, CodesDemande.ClientInconnu).SetArgDisplayNames("client turned off");
        yield return new TestCaseData("demarrer", 0, "alpha", client with { DestroyedAt = _Maintenant }, CodesDemande.ClientInconnu).SetArgDisplayNames("client destroyed");
        yield return new TestCaseData("demarrer", 0, "alpha", client with { Pool = "autre" }, CodesDemande.ClientInconnu).SetArgDisplayNames("client on another pool");
    }

    [TestCaseSource(nameof(Moments))]
    public async Task ExecuterAsync_WhenSomethingChangedSinceTheView_ShouldRefuseBeforeActing(string gestes, int minutes, string? pool, ClientDto client, string? code)
    {
        var (executeur, clients, audit) = Executeur(Reglages(gestes), new ManualTimeProvider(_Maintenant.AddMinutes(minutes)), pool, client);
        var (_, carte) = VuesPortailTests.Construire();
        var demande = Demande(carte, _Maintenant);
        var cible = carte[demande.Serveur];

        var refus = await executeur.ExecuterAsync(demande, cible, JugeDemandes.VersGeste(demande.Geste, cible), CancellationToken.None);

        Assert.That(refus, Is.EqualTo(code));
        await clients.Received(code is null ? 1 : 0).GesteVmAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>());
        await audit.Received(code is null ? 0 : 1).LogAsync(Arg.Any<AppUser>(), AuditActions.Start, Arg.Any<string>(), Arg.Any<string>(), Arg.Is<AuditContext?>(c => !c!.Success));
    }

    private static async Task<(WebSocket Coeur, WebSocket Portail)> PaireAsync()
    {
        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        var client = new TcpClient();
        var accepte = ecoute.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
        var serveur = await accepte;
        return (WebSocket.CreateFromStream(client.GetStream(), new WebSocketCreationOptions { IsServer = false }),
            WebSocket.CreateFromStream(serveur.GetStream(), new WebSocketCreationOptions { IsServer = true }));
    }

    [Test]
    public async Task EnvoyerAsync_WhenThePortalNeverAnswers_ShouldGiveUpAfterItsPatience()
    {
        var (coeur, portail) = await PaireAsync();
        using (portail)
        {
            using var lien = new PortailSyncWebSocket(coeur, null, TimeSpan.FromMilliseconds(300));
            var envoi = lien.EnvoyerAsync(new IssuesDemandes([]), CancellationToken.None);

            var fini = await Task.WhenAny(envoi, Task.Delay(TimeSpan.FromSeconds(5)));

            Assert.That(fini, Is.SameAs(envoi));
            Assert.That(envoi.IsCompletedSuccessfully, Is.False);
        }
    }

    [Test]
    public async Task ExecuteAsync_WhenTheAddressOfTheSettingsChanges_ShouldLeaveTheOpenLinkForTheNewOne()
    {
        var reglages = Substitute.For<ISettingsService>();
        reglages.GetText(PortailSettings.RemoteAddress).Returns("wss://ancien.test:7424/sync");
        reglages.GetText(PortailSettings.RemoteFingerprint).Returns("AA");
        reglages.GetInteger(PortailSettings.PushIntervalSeconds).Returns(1);
        reglages.GetInteger(PortailSettings.MessageKilobytes).Returns(3072);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portail:Certificat"] = "coeur.crt", ["Portail:Cle"] = "coeur.key", ["Encryption:MasterKey"] = Convert.ToBase64String(new byte[32]),
        }).Build();
        var registre = Substitute.For<IClientRegistry>();
        registre.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        var dcs = Substitute.For<IDatacenterRepository>();
        dcs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        var echange = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nouveau = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var synchro = new SynchroPortail(configuration, registre, dcs, Substitute.For<IInventoryService>(), reglages,
            Coeur(Substitute.For<IExecuteurGestesPortail>(), TimeProvider.System), TimeProvider.System, NullLogger<SynchroPortail>.Instance, Substitute.For<IClientState>())
        {
            Ouvrir = async (options, ct) =>
            {
                if (options.Adresse.Host == "nouveau.test")
                    nouveau.TrySetResult();
                var (coeur, portail) = await PaireAsync();
                _ = Task.Run(async () =>
                {
                    using (portail)
                        while ((await portail.ReceiveAsync(new byte[64 * 1024], ct)).MessageType != WebSocketMessageType.Close)
                        {
                            await portail.SendAsync(SerialisationSync.Ecrire(new DemandesPortail([])), WebSocketMessageType.Binary, true, ct);
                            echange.TrySetResult();
                        }
                }, ct);
                return new PortailSyncWebSocket(coeur);
            },
        };

        await synchro.StartAsync(CancellationToken.None);
        await echange.Task.WaitAsync(TimeSpan.FromSeconds(20));
        reglages.GetText(PortailSettings.RemoteAddress).Returns("wss://nouveau.test:7424/sync");
        var fini = await Task.WhenAny(nouveau.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        await synchro.StopAsync(CancellationToken.None);

        Assert.That(fini, Is.SameAs(nouveau.Task));
    }
}
