using System.Net;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Portail;

/// <summary>
///     Portal actions executed end to end: portal (link messages) → core (rechecking, executor)
///     → local connector (signature, veto, catalog) → fake Proxmox.
/// </summary>
[TestFixture]
public sealed class GestesPortailTests
{
    private const string Kid = "k";
    private static readonly DateTimeOffset _Maintenant = DateTimeOffset.UtcNow;
    private ECDsa _Cle = null!;
    private TrousseauCles _Trousseau = null!;
    private ISettingsService _Reglages = null!;
    private FauxProxmox _Proxmox = null!;
    private IProxmoxHttpHandlerFactory _Handlers = null!;
    private IAuditService _Audit = null!;
    private IInventoryService _Inventaire = null!;
    private DatacenterRecord _Datacenter = null!;
    private CoffreMemoire _Coffre = null!;

    [SetUp]
    public void SetUp()
    {
        _Cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _Trousseau = new TrousseauCles();
        _Trousseau.Ajouter(Kid, _Cle.ExportSubjectPublicKeyInfo());
        _Reglages = Substitute.For<ISettingsService>();
        _Reglages.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Reglages.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        _Reglages.GetText(PortailSettings.AllowedGestures).Returns("demarrer,arreter,redemarrer,redemarrerservice");
        _Reglages.GetText(ZoneSettings.VmServices).Returns("application=appsvc|AppSvc");
        _Proxmox = new FauxProxmox();
        _Handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        _Handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Relais(_Proxmox));
        _Audit = Substitute.For<IAuditService>();
        // Proxmox identities active on dc1, account of client "alpha" ready.
        _Coffre = new CoffreMemoire();
        _Coffre.Ecrire(CleSecret.DuProvisionnement("dc1"), "provision");
        _Coffre.Ecrire(CleSecret.DeLaPersonne("dc1", "wilco-client-alpha@wilco", "wilco"), "secret-alpha");
        _Datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
        _Inventaire = Substitute.For<IInventoryService>();
        _Inventaire.FindFreshGuestAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => new GuestContext(_Datacenter, new GuestSummary
        {
            DatacenterId = "dc1", VmId = c.ArgAt<int>(1), DatacenterName = "Prod 1", Name = "web-01", Node = "pve-2", Status = GuestStatuses.Running, Type = GuestType.Qemu, Pool = "alpha"
        }));
    }

    [TearDown]
    public void TearDown()
    {
        _Trousseau.Dispose();
        _Cle.Dispose();
    }

    // Journey validated by PO: "Reboot my VM web-01" goes from the portal, the core checks it again, the signed order reaches the connector,
    // which takes the command from ITS catalog; the prod VM reboots without human arming and the portal receives "done".
    [TestCase(GestePortail.Redemarrer, "/nodes/pve-2/qemu/101/status/reboot")]
    [TestCase(GestePortail.Demarrer, "/nodes/pve-2/qemu/101/status/start")]
    [TestCase(GestePortail.Arreter, "/nodes/pve-2/qemu/101/status/shutdown")]
    [TestCase(GestePortail.RedemarrerService, "/nodes/pve-2/qemu/101/agent/exec")]
    public async Task EchangerAsync_WhenTheClientAsksAPermittedGesture_ShouldRunItOnProdWithoutHumanArmingAndReportDone(GestePortail geste, string chemin)
    {
        var (issue, demande) = await ParcoursAsync(geste);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(new IssueDemande(demande.Id, StatutDemande.Acceptee, null)));
            Assert.That(_Proxmox.Ecritures, Is.EqualTo(new[] { "POST " + chemin }));
        });
        if (geste == GestePortail.RedemarrerService)
            Assert.That(_Proxmox.Formulaires.Single(), Is.EqualTo("command=systemctl&command=restart&command=appsvc"));
        // The action goes with the client's Proxmox account, never with wilco-systeme or the datacenter token.
        Assert.That(_Proxmox.Jetons.Single(), Is.EqualTo("PVEAPIToken=wilco-client-alpha@wilco!wilco=secret-alpha"));
        await _Audit.Received(1).LogAsync(Arg.Is<AppUser>(u => u.Id == PortailZone.Principal && u.Email == "portail alpha/jean@alpha"),
            ExecuteurGestesPortail.Action(geste), AuditEntityTypes.VirtualMachine, "101",
            Arg.Is<AuditContext?>(c => Detail(c, true, "Portail_Audit_Acceptee")));
        await _Audit.Received(1).LogAsync(Arg.Any<AppUser>(), ExecuteurGestesPortail.Action(geste), AuditEntityTypes.VirtualMachine, "101",
            Arg.Is<AuditContext?>(c => Detail(c, true, "Portail_Audit_Executee")));
    }

    // The connector reads ITS setting again: an action that the core allows but it does not is refused, nothing is sent, the portal receives the
    // failure.
    [Test]
    public async Task EchangerAsync_WhenTheConnectorSettingForbidsTheGesture_ShouldSendNothingAndReportFailure()
    {
        var reglagesConnecteur = Substitute.For<ISettingsService>();
        reglagesConnecteur.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        reglagesConnecteur.GetText(PortailSettings.AllowedGestures).Returns("demarrer");

        var (issue, demande) = await ParcoursAsync(GestePortail.Arreter, reglagesConnecteur);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.Echec)));
            Assert.That(_Proxmox.Ecritures, Is.Empty);
        });
        await _Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.Shutdown, AuditEntityTypes.VirtualMachine, "101",
            Arg.Is<AuditContext?>(c => Detail(c, false, "Portail_Audit_Echouee")));
    }

    // Invariant 22: an action that the core setting does not allow is refused by the core, audited, and never reaches the connector.
    [Test]
    public async Task EchangerAsync_WhenTheCoreSettingForbidsTheGesture_ShouldRefuseAndAuditWithoutAnyOrder()
    {
        _Reglages.GetText(PortailSettings.AllowedGestures).Returns("demarrer,arreter,redemarrer");

        var (issue, demande) = await ParcoursAsync(GestePortail.RedemarrerService);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.GesteInterdit)));
            Assert.That(_Proxmox.Ecritures, Is.Empty);
        });
        await _Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.GuestRestartService, AuditEntityTypes.VirtualMachine, "101",
            Arg.Is<AuditContext?>(c => Detail(c, false, "Portail_Audit_Refusee")));
    }

    // The VM has disappeared from the inventory: refused "unavailable", never an order.
    [Test]
    public async Task ExecuterAsync_WhenTheVmIsGone_ShouldRefuseUnavailable()
    {
        _Inventaire.FindFreshGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.NotFound("absente"));

        var (issue, _) = await ParcoursAsync(GestePortail.Redemarrer);

        Assert.That(issue.Code, Is.EqualTo(CodesDemande.Indisponible));
        Assert.That(_Proxmox.Ecritures, Is.Empty);
    }

    // Invariant 23: the portal account only carries a portal action; a generic write, another catalog action: refused.
    [Test]
    public async Task ExecuterAsync_WhenThePortalAccountCarriesAWriteOrAnotherGesture_ShouldRefuseBeforeProxmox()
    {
        using var connecteur = Connecteur(_Reglages);
        var portail = new Emetteur(PortailZone.Principal, "portail", NatureEmetteur.Systeme, null, null, "alpha");

        var ecriture = await connecteur.ExecuterAsync(Signer(Ordre(portail, new Ecriture(CibleEcriture.Pve, "POST", "nodes/pve-2/qemu/101/status/stop", [], 20))),
            null, CancellationToken.None);
        var ballon = await connecteur.ExecuterAsync(Signer(Ordre(portail, new Geste(GestesVm.Ballon, CatalogueVm.Ballon("pve-2", 101, 512)))), null,
            CancellationToken.None);
        var autreService = await connecteur.ExecuterAsync(Signer(Ordre(portail,
            new Geste(GestesVm.RedemarrerService, CatalogueVm.RedemarrerService("pve-2", 101, "sshd")))), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ecriture.Code, Is.EqualTo(nameof(CodeRefus.HorsPortail)));
            Assert.That(ballon.Code, Is.EqualTo(nameof(CodeRefus.HorsPortail)));
            Assert.That(autreService.Statut, Is.Not.EqualTo(StatutResultat.Ok));
            Assert.That(_Proxmox.Ecritures, Is.Empty);
        });
    }

    // Non-regression: the same action in the name of an unarmed person stays refused on a prod (only the portal account is exempt).
    [Test]
    public async Task ExecuterAsync_WhenAPersonSendsThePortalGestureUnarmed_ShouldStillRefuse()
    {
        using var connecteur = Connecteur(_Reglages);
        var personne = new Emetteur("user:alice", "alice@example.com", NatureEmetteur.Personne, null, null);

        var resultat = await connecteur.ExecuterAsync(Signer(Ordre(personne, new Geste(GestesVm.Redemarrer, [new(GestesVm.Noeud, "pve-2"), new(GestesVm.VmId, "101")]))),
            null, CancellationToken.None);

        Assert.That(resultat.Statut, Is.Not.EqualTo(StatutResultat.Ok));
        Assert.That(_Proxmox.Ecritures, Is.Empty);
    }

    // Invariant 13: the catalog power actions only accept node and VM number, and the shutdown is always clean.
    [Test]
    public void Ecriture_WhenAPowerGestureCarriesAnExtraArgument_ShouldRefuse()
    {
        var bons = new List<ChampFormulaire> { new(GestesVm.Noeud, "pve-2"), new(GestesVm.VmId, "101") };

        Assert.Multiple(() =>
        {
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.Arreter, bons), false, new Dictionary<string, ServiceVm>())!.Path,
                Is.EqualTo("nodes/pve-2/qemu/101/status/shutdown"));
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.Arreter, [.. bons, new("forceStop", "1")]), false, new Dictionary<string, ServiceVm>()), Is.Null);
        });
    }

    [TestCase("demarrer", GestesVm.Demarrer, true)]
    [TestCase("demarrer", GestesVm.Arreter, false)]
    [TestCase(" Arreter ,redemarrer", GestesVm.Arreter, true)]
    [TestCase("", GestesVm.Demarrer, false)]
    [TestCase("demarrer,arreter,redemarrer,redemarrerservice", GestesVm.Ballon, false)]
    public void Permis_WhenReadingTheConnectorSetting_ShouldAllowOnlyListedPortalGestures(string reglage, string nom, bool permis) =>
        Assert.That(PortailZone.Permis(new Geste(nom, []), reglage), Is.EqualTo(permis));

    /// <summary>One round of the link: the portal sends up the request (serialized as on the wire), the core processes it, the outcome goes back.</summary>
    private async Task<(IssueDemande Issue, DemandePortail Demande)> ParcoursAsync(GestePortail geste, ISettingsService? reglagesConnecteur = null)
    {
        using var connecteur = Connecteur(reglagesConnecteur ?? _Reglages);
        var armement = new ArmementCoeur(new ArmingService(TimeProvider.System, _Reglages), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), null);
        var emetteur = new EmetteurOrdres("local", new SignataireOrdres(Kid, _Cle), armement, () => TimeSpan.FromSeconds(30), TimeProvider.System);
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.GesteVmAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>())
            .Returns(async c => (await emetteur.EnvoyerAsync(c.ArgAt<DatacenterRecord>(0), c.ArgAt<AppUser>(1), c.ArgAt<Geste>(2),
                (enveloppe, t) => connecteur.ExecuterAsync(enveloppe, null, t), c.ArgAt<CancellationToken>(3))).Donnees);
        var coeur = new CoeurSync(new ExecuteurGestesPortail(_Inventaire, clients, _Audit, NullLogger<ExecuteurGestesPortail>.Instance), TimeProvider.System,
            NullLogger<CoeurSync>.Instance);

        var ids = new IdentifiantsOpaques(new byte[32]);
        var permis = JugeDemandes.Permis(_Reglages.GetText(PortailSettings.AllowedGestures));
        var (poussee, carte) = VuesPortail.Construire([new ClientPortail(new ClientDto { Code = "alpha", Name = "Alpha", DatacenterId = "dc1", Pool = "alpha", Active = true },
            [new GuestSummary { DatacenterId = "dc1", DatacenterName = "Prod 1", VmId = 101, Name = "web-01", Node = "pve-1", Status = GuestStatuses.Running, Pool = "alpha" }])], ids, _Maintenant, permis);
        var demande = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", ids.Pour("dc1", 101), geste, "jean@alpha", DateTimeOffset.UtcNow);
        var lien = new PortailSimule(demande);

        await SynchroPortail.EchangerAsync(lien, poussee, carte, coeur, permis, TimeSpan.FromMinutes(10), CancellationToken.None);

        Assert.That(lien.Vue!.Vues.Single().Gestes, Is.EquivalentTo(permis), "les boutons du portail suivent le réglage du cœur");
        return (lien.Issues.Single(), demande);
    }

    private ConnecteurLocal Connecteur(ISettingsService reglages)
    {
        var connecteur = new ConnecteurLocal("local", _Trousseau, _Handlers, new ArmementCoeur(new ArmingService(TimeProvider.System, _Reglages),
            Substitute.For<ITokenArmingGrants>(), Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), null), reglages,
            TimeProvider.System, NullLogger.Instance, coffre: _Coffre);
        connecteur.Ouvrir(ProxmoxConnection.From(_Datacenter));
        return connecteur;
    }

    // Two copies in a row read the same cluster/nextid (creation not yet visible); the second takes the next one.
    [TestCase(150, null, 150)]
    [TestCase(150, 150, 151)]
    [TestCase(150, 152, 153)]
    [TestCase(160, 152, 160)]
    public void NumeroLibre_WhenNextIdAlreadyGiven_ShouldTakeTheFollowingOne(int lu, int? donne, int attendu) =>
        Assert.That(ExecuteurGestesPortail.NumeroLibre(lu, donne), Is.EqualTo(attendu));

    // Restore requested by a client: the core chooses the number of the copy (or stops the VM first), the connector translates from ITS catalog.
    [TestCase(ModeRestauration.ACote, "POST /nodes/pve-2/qemu", "vmid=150&archive=pbs-nas%3Abackup%2Fvzdump-qemu-101-2026_11_03-02_14_00.vma.zst&name=web-01-restauration&pool=alpha&onboot=0")]
    [TestCase(ModeRestauration.SurPlace, "POST /nodes/pve-2/qemu", "vmid=101&archive=pbs-nas%3Abackup%2Fvzdump-qemu-101-2026_11_03-02_14_00.vma.zst&force=1")]
    public async Task EchangerAsync_WhenTheClientRestoresABackup_ShouldRunTheCatalogueRestoreAndAuditIt(ModeRestauration mode, string ecriture, string formulaire)
    {
        _Reglages.GetText(PortailSettings.AllowedGestures).Returns("arreter,restaurer");
        _Reglages.GetInteger(PortailSettings.RestoreStopSeconds).Returns(30);
        _Reglages.GetInteger(PortailSettings.RequestValidityMinutes).Returns(10);
        using var connecteur = Connecteur(_Reglages);
        var armement = new ArmementCoeur(new ArmingService(TimeProvider.System, _Reglages), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), null);
        var emetteur = new EmetteurOrdres("local", new SignataireOrdres(Kid, _Cle), armement, () => TimeSpan.FromSeconds(30), TimeProvider.System);
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.GesteVmAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>())
            .Returns(async c => (await emetteur.EnvoyerAsync(c.ArgAt<DatacenterRecord>(0), c.ArgAt<AppUser>(1), c.ArgAt<Geste>(2),
                (enveloppe, t) => connecteur.ExecuterAsync(enveloppe, null, t), c.ArgAt<CancellationToken>(3))).Donnees);
        var usine = new ProxmoxClientFactory(_Handlers, new ArmingService(TimeProvider.System, _Reglages), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), _Reglages, TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => usine.CreateReader(_Datacenter));
        var coeur = new CoeurSync(new ExecuteurGestesPortail(_Inventaire, clients, _Audit, NullLogger<ExecuteurGestesPortail>.Instance, _Reglages), TimeProvider.System,
            NullLogger<CoeurSync>.Instance);
        var ids = new IdentifiantsOpaques(new byte[32]);
        var permis = JugeDemandes.Permis(_Reglages.GetText(PortailSettings.AllowedGestures));
        var volume = "pbs-nas:backup/vzdump-qemu-101-2026_11_03-02_14_00.vma.zst";
        var (poussee, carte) = VuesPortail.Construire([new ClientPortail(new ClientDto { Code = "alpha", Name = "Alpha", DatacenterId = "dc1", Pool = "alpha", Active = true },
            [new GuestSummary { DatacenterId = "dc1", DatacenterName = "Prod 1", VmId = 101, Name = "web-01", Node = "pve-1", Status = GuestStatuses.Running, Pool = "alpha" }],
            [new BackupCopyDto("dc1", 101, _Maintenant.AddDays(-1), 1L << 30, "pbs-nas", volume)]) { Creations = new Dictionary<int, GuestCreation> { [101] = new(null, DateTimeOffset.FromUnixTimeSeconds(1700000000)) } }],
            ids, _Maintenant, permis);
        var sauvegarde = poussee.Vues[0].Serveurs[0].Sauvegardes![0].Id;
        var demande = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", ids.Pour("dc1", 101), GestePortail.Restaurer, "jean@alpha", DateTimeOffset.UtcNow,
            new Restauration(sauvegarde, mode, false, mode == ModeRestauration.SurPlace ? "web-01" : null));
        var lien = new PortailSimule(demande);

        await SynchroPortail.EchangerAsync(lien, poussee, carte, coeur, permis, TimeSpan.FromMinutes(10), CancellationToken.None);
        // In place, waiting for the shutdown happens outside the round; the outcome goes back in a later round.
        var dansLeTour = lien.Issues.Count;
        for (var essai = 0; essai < 100 && lien.Issues.Count == 0; essai++)
        {
            await Task.Delay(100);
            await SynchroPortail.EchangerAsync(lien, poussee, carte, coeur, permis, TimeSpan.FromMinutes(10), CancellationToken.None);
        }

        Assert.That(dansLeTour, Is.EqualTo(mode == ModeRestauration.SurPlace ? 0 : 1), "sur place : aucun tour bloqué par l'arrêt");
        Assert.That(lien.Issues.Single(), Is.EqualTo(new IssueDemande(demande.Id, StatutDemande.Acceptee, null)));
        Assert.That(_Proxmox.Ecritures.Last(), Is.EqualTo(ecriture));
        Assert.That(_Proxmox.Formulaires.Last(), Is.EqualTo(formulaire));
        Assert.That(_Proxmox.Ecritures.Any(e => e.EndsWith("/status/shutdown", StringComparison.Ordinal)), Is.EqualTo(mode == ModeRestauration.SurPlace),
            "sur place, le serveur est arrêté d'abord ; à côté, il ne bouge pas");
        await _Audit.Received().LogAsync(Arg.Any<AppUser>(), AuditActions.Restore, AuditEntityTypes.VirtualMachine, "101", Arg.Is<AuditContext?>(a => Detail(a, true, "Portail_Audit_Executee")));
    }

    private static bool Detail(AuditContext? contexte, bool succes, string cle) =>
        contexte is not null && contexte.Success == succes && contexte.Detail is { } detail && detail.Parts.Any(p => p.Key == cle);

    private static Ordre Ordre(Emetteur emetteur, CorpsOrdre corps)
    {
        var now = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc1", emetteur, null, corps);
    }

    private EnveloppeSignee Signer(Ordre ordre) => new SignataireOrdres(Kid, _Cle).Signer(ordre);

    /// <summary>Portal seen from the core: messages passed through the strict serialization of the link, a single request sent up.</summary>
    private sealed class PortailSimule(DemandePortail demande) : IPortailSync
    {
        private bool _Envoyee;

        public PousseeVues? Vue { get; private set; }

        public List<IssueDemande> Issues { get; } = [];

        public Task<DemandesPortail> EnvoyerAsync(MessageSync message, CancellationToken ct)
        {
            switch (SerialisationSync.Lire(SerialisationSync.Ecrire(message)))
            {
                case PousseeVues vue:
                    Vue = vue;
                    break;
                case IssuesDemandes issues:
                    Issues.AddRange(issues.Issues);
                    break;
            }

            var reponse = _Envoyee ? [] : new[] { demande };
            _Envoyee = true;
            return Task.FromResult((DemandesPortail)SerialisationSync.Lire(SerialisationSync.Ecrire(new DemandesPortail(reponse)))!);
        }
    }

    /// <summary>Fake Proxmox: Linux configuration on read, a UPID on every write, writes recorded.</summary>
    private sealed class FauxProxmox
    {
        public List<string> Ecritures { get; } = [];

        public List<string> Formulaires { get; } = [];

        /// <summary>Authentication header of each write.</summary>
        public List<string> Jetons { get; } = [];

        public async Task<HttpResponseMessage> RepondreAsync(HttpRequestMessage requete)
        {
            var chemin = requete.RequestUri!.AbsolutePath;
            if (requete.Method == HttpMethod.Get && chemin.EndsWith("/cluster/nextid", StringComparison.Ordinal))
                return Json("{\"data\":\"150\"}", requete);
            // The VM runs until the requested shutdown, then it is stopped (restore in place).
            if (requete.Method == HttpMethod.Get && chemin.EndsWith("/status/current", StringComparison.Ordinal))
                return Json(Ecritures.Any(e => e.EndsWith("/status/shutdown", StringComparison.Ordinal)) ? "{\"data\":{\"status\":\"stopped\"}}" : "{\"data\":{\"status\":\"running\"}}", requete);
            if (requete.Method == HttpMethod.Get)
                return Json("{\"data\":{\"ostype\":\"l26\",\"meta\":\"creation-qemu=9.0.2,ctime=1700000000\"}}", requete);
            Ecritures.Add($"{requete.Method} {requete.RequestUri!.AbsolutePath.Replace("/api2/json", "", StringComparison.Ordinal)}");
            Jetons.Add(requete.Headers.TryGetValues("Authorization", out var jeton) ? string.Join(' ', jeton) : "");
            if (requete.Content is not null)
                Formulaires.Add(await requete.Content.ReadAsStringAsync());
            return Json("{\"data\":\"UPID:pve-2:00000001:00000001:00000001:qmreboot:101:root@pam:\"}", requete);
        }

        private static HttpResponseMessage Json(string texte, HttpRequestMessage requete) =>
            new(HttpStatusCode.OK) { Content = new StringContent(texte), RequestMessage = requete };
    }

    private sealed class CoffreMemoire : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Secrets = new(StringComparer.Ordinal);

        public string? Lire(CleSecret cle) => _Secrets.GetValueOrDefault(cle.Texte);

        public void Ecrire(CleSecret cle, string valeur) => _Secrets[cle.Texte] = valeur;

        public bool Effacer(CleSecret cle) => _Secrets.Remove(cle.Texte);
    }

    private sealed class Relais(FauxProxmox proxmox) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => proxmox.RepondreAsync(request);
    }
}
