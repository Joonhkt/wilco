using System.Security.Cryptography;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>
///     Tunnel cut: a read says "Proxmox unreachable" (the followed task waits for its return instead of being lost), like an order that
///     never left; a write already sent keeps its unknown outcome.
/// </summary>
[TestFixture]
public sealed class CoupureTunnelTests
{
    private static readonly AppUser _User = new("u1", "moi@example.org", [], null, null);
    private ECDsa _Cle = null!;
    private ArmingService _Armement = null!;
    private IConnecteurZone _Connecteur = null!;
    private EmetteurOrdres _Emetteur = null!;

    [SetUp]
    public void SetUp()
    {
        _Cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _Connecteur = Substitute.For<IConnecteurZone>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Armement = new ArmingService(TimeProvider.System, settings);
        var armement = new ArmementCoeur(_Armement, Substitute.For<ITokenArmingGrants>(), Substitute.For<IDatacenterRepository>(),
            Substitute.For<IPbsServerRepository>(), null);
        _Emetteur = new EmetteurOrdres("prod1", new SignataireOrdres("k", _Cle), armement, () => TimeSpan.FromSeconds(60), TimeProvider.System);
    }

    [TearDown]
    public void TearDown() => _Cle.Dispose();

    [TestCase(CodesTunnel.Absent)]
    [TestCase(CodesTunnel.Delai)]
    [TestCase(CodesTunnel.Inconnu)]
    [TestCase(CodesTunnel.IssueInconnue)]
    public async Task SendAsync_WhenTheTunnelIsCutDuringARead_ShouldSayProxmoxIsUnreachable(string code)
    {
        Repondre(code);
        var transport = new TransportDistant(Datacenter(), _Connecteur, _Emetteur);

        var erreur = (await Assert.CatchAsync<ApiException>(() => transport.SendAsync(HttpMethod.Get, "nodes/pve1/tasks/UPID/status", null, null, TimeSpan.FromSeconds(5),
            CancellationToken.None)))!;

        Assert.Multiple(() =>
        {
            Assert.That(erreur.Code, Is.EqualTo(ApiErrorCodes.ProxmoxUnreachable));
            Assert.That(TaskNodeWaitRules.Classify(erreur.Code == ApiErrorCodes.ProxmoxUnreachable, (erreur as ProxmoxApiException)?.ProxmoxStatus, erreur.Message, null),
                Is.EqualTo(TaskReadFailure.NodeUnreachable), "la tâche suivie attend le retour du tunnel");
        });
    }

    [Test]
    public async Task SendAsync_WhenAWriteFindsNoTunnel_ShouldSayProxmoxIsUnreachableNotForbidden()
    {
        Repondre(CodesTunnel.Absent);

        var erreur = (await Assert.CatchAsync<ApiException>(EcrireAsync))!;

        Assert.That((erreur.Code, erreur.StatusCode), Is.EqualTo((ApiErrorCodes.ProxmoxUnreachable, 503)), "l'ordre n'est jamais parti");
    }

    [TestCase(CodesTunnel.Delai)]
    [TestCase(CodesTunnel.Inconnu)]
    [TestCase(CodesTunnel.IssueInconnue)]
    public async Task SendAsync_WhenTheTunnelIsCutDuringAWrite_ShouldKeepTheUnknownOutcome(string code)
    {
        Repondre(code);

        var erreur = (await Assert.CatchAsync<ApiException>(EcrireAsync))!;

        Assert.That((erreur.Code, erreur.StatusCode), Is.EqualTo((ApiErrorCodes.InvalidState, 409)), "la commande a pu s'exécuter");
    }

    [TestCase("pkg-status", ApiErrorCodes.ProxmoxUnreachable)]
    [TestCase("pkg-update", ApiErrorCodes.InvalidState)]
    [TestCase("commande-inconnue", ApiErrorCodes.InvalidState)]
    public async Task EnvoyerAsync_WhenTheTunnelIsCutDuringANodeCommand_ShouldOnlyCallAReadUnreachable(string commande, string attendu)
    {
        Repondre(CodesTunnel.IssueInconnue);

        var erreur = (await Assert.CatchAsync<ApiException>(() => _Emetteur.EnvoyerAsync(Datacenter(), _User, new CommandeNoeud(commande, "pve1", []),
            (enveloppe, token) => _Connecteur.ExecuterAsync(enveloppe, null, token), CancellationToken.None)))!;

        Assert.That(erreur.Code, Is.EqualTo(attendu));
    }

    [Test]
    public async Task LireAsync_WhenTheTunnelIsCutDuringAProvisioningPass_ShouldKeepTheUnknownOutcome()
    {
        // System order sent like a read, but it writes accounts.
        Repondre(CodesTunnel.IssueInconnue);

        var erreur = (await Assert.CatchAsync<ApiException>(() => _Emetteur.LireAsync(Datacenter(), new ProvisionnerZone([], 30),
            (enveloppe, token) => _Connecteur.ExecuterAsync(enveloppe, null, token), CancellationToken.None)))!;

        Assert.That(erreur.Code, Is.EqualTo(ApiErrorCodes.InvalidState));
    }

    [Test]
    public async Task ExecuteAsync_WhenTheTunnelIsCut_ShouldBeAnUnreachableNodeLikeInTheDemo()
    {
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.NodeCommandAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SshNodeTarget>(),
                Arg.Any<Func<IReadOnlyList<string>, Task>>(), Arg.Any<CancellationToken>())
            .Returns<Task<NodeShellResult>>(_ => throw new ApiException(ApiErrorCodes.ProxmoxUnreachable, "Proxmox « Prod 1 » injoignable.", 503));
        var shell = new ConnecteurNodeShell(clients);

        await Assert.ThrowsAsync<NodeShellUnreachableException>(() => shell.ExecuteAsync(new NodeShellTarget(Datacenter(), _User, "pve1", "10.0.0.1", null, false),
            "pkg-status", _ => Task.CompletedTask, CancellationToken.None));
    }

    [Test]
    public async Task ExecuteAsync_WhenTheAnswerOfANodeCommandIsLost_ShouldBeAnInterruptedCommandSoThatItIsAudited()
    {
        Repondre(CodesTunnel.IssueInconnue);
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.NodeCommandAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SshNodeTarget>(),
                Arg.Any<Func<IReadOnlyList<string>, Task>>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await _Emetteur.EnvoyerAsync(Datacenter(), _User, new CommandeNoeud("pkg-update", "pve1", []),
                    (enveloppe, token) => _Connecteur.ExecuterAsync(enveloppe, null, token), CancellationToken.None);
                return new NodeShellResult(0, "");
            });
        var shell = new ConnecteurNodeShell(clients);

        await Assert.ThrowsAsync<NodeShellInterruptedException>(() => shell.ExecuteAsync(new NodeShellTarget(Datacenter(), _User, "pve1", "10.0.0.1", null),
            "pkg-update", _ => Task.CompletedTask, CancellationToken.None));
    }

    [Test]
    public async Task ExecuteAsync_WhenTheConnectorKeepsAnotherHostKey_ShouldGiveTheOneItSaw()
    {
        Repondre("other-host-key", details: "SHA256:vue");

        var erreur = await Assert.ThrowsAsync<NodeShellHostKeyException>(() => CommanderAsync("pkg-update"));

        Assert.That(erreur!.Seen, Is.EqualTo("SHA256:vue"));
    }

    [Test]
    public async Task ExecuteAsync_WhenTheConnectorHasNeverSeenTheNode_ShouldAskToTryItFirst()
    {
        Repondre("first-contact");

        var erreur = (await Assert.CatchAsync<ApiException>(() => CommanderAsync("pkg-update")))!;

        Assert.That((erreur.StatusCode, erreur.Message), Is.EqualTo((409, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.NodeSsh_TryFirst, "pve1"))));
    }

    [TestCase("pkg-status")]
    [TestCase("pkg-update")]
    public async Task ExecuteAsync_WhenTheConnectorDoesNotReachTheNode_ShouldSayThatNothingWasStarted(string commande)
    {
        Repondre("node-unreachable", "Permission denied (publickey).");

        var erreur = await Assert.CatchAsync(() => CommanderAsync(commande));

        Assert.That(erreur, Is.InstanceOf<NodeShellUnreachableException>(), "jamais « issue inconnue »");
        Assert.That(erreur!.Message, Does.Contain("rien n'a été lancé").And.Contain("Permission denied (publickey)."));
    }

    /// <summary>Command of a node through the real emitter, answered by <see cref="Repondre" />.</summary>
    private Task CommanderAsync(string commande)
    {
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.NodeCommandAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SshNodeTarget>(),
                Arg.Any<Func<IReadOnlyList<string>, Task>>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await _Emetteur.EnvoyerAsync(Datacenter(), _User, new CommandeNoeud(commande, "pve1", []),
                    (enveloppe, token) => _Connecteur.ExecuterAsync(enveloppe, null, token), CancellationToken.None);
                return new NodeShellResult(0, "");
            });
        return new ConnecteurNodeShell(clients).ExecuteAsync(new NodeShellTarget(Datacenter(), _User, "pve1", "10.0.0.1", null), commande, _ => Task.CompletedTask,
            CancellationToken.None);
    }

    [Test]
    public async Task ExecuteAsync_WhenTheConnectorRefuses_ShouldKeepTheRefusal()
    {
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.NodeCommandAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SshNodeTarget>(),
                Arg.Any<Func<IReadOnlyList<string>, Task>>(), Arg.Any<CancellationToken>())
            .Returns<Task<NodeShellResult>>(_ => throw ApiException.Locked("Prod 1 est en lecture seule.", "Prod 1"));
        var shell = new ConnecteurNodeShell(clients);

        await Assert.ThrowsAsync<ApiException>(() => shell.ExecuteAsync(new NodeShellTarget(Datacenter(), _User, "pve1", "10.0.0.1", null),
            "pkg-update", _ => Task.CompletedTask, CancellationToken.None));
    }

    // Armed here, refused over there: "arm it first" would send the person round in circles.
    [TestCase(false, ApiErrorCodes.DatacenterLocked)]
    [TestCase(true, ApiErrorCodes.Forbidden)]
    public async Task SendAsync_WhenTheConnectorSaysNotArmed_ShouldAskToArmOnlyIfItIsNot(bool arme, string attendu)
    {
        if (arme)
            _Armement.Arm(_User.Id, Datacenter());
        Repondre(CodesVeto.NonArme, "dc1");

        var erreur = (await Assert.CatchAsync<ApiException>(EcrireAsync))!;

        Assert.That((erreur.Code, erreur.StatusCode), Is.EqualTo((attendu, 403)));
    }

    [TestCase(CodesTunnel.Absent, true)]
    [TestCase(CodesTunnel.Delai, true)]
    [TestCase(CodesTunnel.Inconnu, true)]
    [TestCase(CodesTunnel.IssueInconnue, true)]
    [TestCase("coupure", true)]
    [TestCase("annulation", true)]
    [TestCase("erreur de Proxmox", false)]
    public async Task SendAsync_WhenAWriteHasNoAnswer_ShouldNeverUseItsNumberAgain(string issue, bool clos)
    {
        var numeros = new DirectNumbers();
        var suivant = 0;
        Task<string?> NumeroAsync() => numeros.GetAsync(1, ["1111"], _ => Task.FromResult<string?>($"1111-{++suivant}"));
        OperationScope.Direct = numeros;
        OperationScope.Current = await NumeroAsync();
        Exception? panne = issue switch
        {
            "coupure" => new ProxmoxTransportException(ApiErrorCodes.ProxmoxUnreachable, "", 503, null, null, null),
            "annulation" => new OperationCanceledException(),
            "erreur de Proxmox" => new ProxmoxTransportException(ApiErrorCodes.ProxmoxError, "", 502, 500, null, null),
            _ => null
        };
        if (panne is null)
            Repondre(issue);
        else
            _Connecteur.ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<Resultat>(panne));

        await Assert.CatchAsync(EcrireAsync);

        Assert.That(await NumeroAsync(), Is.EqualTo(clos ? "1111-2" : "1111-1"));
    }

    private Task<JsonElement> EcrireAsync() =>
        new ConnecteurTransport(Datacenter(), _User, new TransportDistant(Datacenter(), _Connecteur, _Emetteur), _Connecteur, _Emetteur)
            .SendAsync(HttpMethod.Post, "nodes/pve1/qemu/100/status/start", [], null, TimeSpan.FromSeconds(5), CancellationToken.None);

    private void Repondre(string code, string? raison = null, string? details = null) =>
        _Connecteur.ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>())
            .Returns(new Resultat("o1", StatutResultat.Erreur, code, null, raison, null, null, 0) { Details = details });

    private static DatacenterRecord Datacenter() =>
        new() { Id = "dc1", Name = "Prod 1", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
}
