using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     One Proxmox account per portal client, limited to what is needed on that client's infrastructure only: name, plan,
///     ACL on the client's pool only, choice of token for a portal
///     action (never wilco-systeme nor the datacenter token), provisioning token guard, then end to end against the fake Proxmox.
/// </summary>
[TestFixture]
public sealed class CompteClientTests
{
    private const string Dc = "dc1";
    private const string Alpha = "wilco-client-alpha@wilco";
    private static readonly DateTimeOffset _Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static ProxmoxIdentityWish Client(string code = "alpha", string pool = "alpha", bool active = true) =>
        new(ProxmoxPersonKind.Client, ProxmoxIdentityRules.ClientExternalId(code), code, null, active, null, pool);

    private static Emetteur Portail(string? client = "alpha") => new(PortailZone.Principal, "portail alpha/jean", NatureEmetteur.Systeme, null, null, client);

    private static KeyValuePair<string, string?> F(string key, string value) => new(key, value);

    private static ProxmoxAclSnapshot Snap(IEnumerable<ProxmoxAclEntry> entries) =>
        new([.. entries], new Dictionary<string, IReadOnlyCollection<string>> { ["wilco-portail"] = ["VM.PowerMgmt"] });

    // ---- account name

    [TestCase("alpha", Alpha)]
    [TestCase("client-42.b_c", "wilco-client-client-42.b_c@wilco")]
    [TestCase("Alpha", null)]
    [TestCase("a b", null)]
    [TestCase("a:b", null)]
    [TestCase("a!b", null)]
    [TestCase(".a", null)]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void ClientUserId_WhenReadingTheClientCode_ShouldGiveASafeProxmoxNameOrNothing(string? code, string? expected) =>
        Assert.That(ProxmoxIdentityRules.ClientUserId(code), Is.EqualTo(expected));

    [Test]
    public void IsClientUser_WhenAPersonOrAnAssumedAccount_ShouldBeFalse() =>
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxIdentityRules.IsClientUser(Alpha), Is.True);
            Assert.That(ProxmoxIdentityRules.IsClientUser("wilco-client-alpha@wilco@wilco"), Is.False);
            Assert.That(ProxmoxIdentityRules.IsClientUser("wilco-systeme@wilco"), Is.False);
            Assert.That(ProxmoxIdentityRules.IsClientUser("wilco-client-alpha@pve"), Is.False);
        });

    // ---- plan and ACL (pure core)

    [Test]
    public void Plan_WhenANewClient_ShouldCreateAUserInNoGroupWithOneTokenThenItsPoolAcl()
    {
        var plan = ProxmoxIdentityRules.Plan([Client()], [], _Now, 90);
        var acl = ProxmoxIdentityRules.Acls([Client()], plan, Snap([]));

        Assert.Multiple(() =>
        {
            Assert.That(plan.Select(a => (a.Kind, a.UserId, a.Group, a.TokenName)), Is.EqualTo(new[]
            {
                (ProxmoxIdentityActionKind.CreateUser, Alpha, (string?)null, (string?)null), (ProxmoxIdentityActionKind.CreateToken, Alpha, null, "wilco")
            }));
            Assert.That(acl.Select(a => (a.Kind, a.UserId, a.Path)), Is.EqualTo(new[] { (ProxmoxIdentityActionKind.GrantAcl, Alpha, (string?)"/pool/alpha") }));
        });
    }

    [Test]
    public void Plan_WhenAClientAccountWasPutInAGroup_ShouldTakeItOutOfEveryGroup()
    {
        var actual = new ProxmoxActualUser(Alpha, "client:alpha", true, ["wilco-admin-infra"], [new ProxmoxActualToken("wilco", _Now.AddDays(80).ToUnixTimeSeconds())]);

        var plan = ProxmoxIdentityRules.Plan([Client()], [actual], _Now, 90);

        Assert.That(plan.Single(), Is.EqualTo(new ProxmoxIdentityAction(ProxmoxIdentityActionKind.UpdateGroup, Alpha, "")));
    }

    // A server that enters or leaves the pool follows on its own (pool ACL); a pool changed in the registry moves the ACL.
    [Test]
    public void Acls_WhenClientTheClientPoolChanged_ShouldGrantTheNewPoolAndRevokeTheOldOne()
    {
        var acl = new[] { new ProxmoxAclEntry("/pool/alpha", "user", Alpha, "wilco-portail") };

        var actions = ProxmoxIdentityRules.Acls([Client(pool: "alpha-2")], [], Snap(acl));

        Assert.That(actions.Select(a => (a.Kind, a.Path)), Is.EqualTo(new[]
        {
            (ProxmoxIdentityActionKind.GrantAcl, (string?)"/pool/alpha-2"), (ProxmoxIdentityActionKind.RevokeAcl, "/pool/alpha")
        }));
    }

    [Test]
    public void Acls_WhenClientTheAclIsAlreadyThere_ShouldDoNothing() =>
        Assert.That(ProxmoxIdentityRules.Acls([Client()], [], Snap([new ProxmoxAclEntry("/pool/alpha", "user", Alpha, "wilco-portail")])), Is.Empty);

    // Client removed (or disabled): their account goes with its tokens, Proxmox removes its ACLs with it.
    [Test]
    public void Plan_WhenTheClientIsRemoved_ShouldDeleteItsTokenThenItsUserAndNotTouchTheAcl()
    {
        var actual = new ProxmoxActualUser(Alpha, "client:alpha", true, [], [new ProxmoxActualToken("wilco", _Now.AddDays(80).ToUnixTimeSeconds())]);
        var acl = new[] { new ProxmoxAclEntry("/pool/alpha", "user", Alpha, "wilco-portail") };

        foreach (var wishes in new[] { Array.Empty<ProxmoxIdentityWish>(), [Client(active: false)] })
        {
            var plan = ProxmoxIdentityRules.Plan(wishes, [actual], _Now, 90);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Select(a => a.Kind), Is.EqualTo(new[] { ProxmoxIdentityActionKind.DeleteToken, ProxmoxIdentityActionKind.DeleteUser }));
                Assert.That(ProxmoxIdentityRules.Acls(wishes, plan, Snap(acl)), Is.Empty);
            });
        }
    }

    [TestCase("labo")]
    [TestCase("")]
    [TestCase("a/b")]
    public void Plan_WhenThePoolIsNotUsable_ShouldGiveNoAccount(string pool) =>
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxIdentityRules.Plan([Client(pool: pool)], [], _Now, 90), Is.Empty);
            Assert.That(ProxmoxIdentityRules.Acls([Client(pool: pool)], [], Snap([])), Is.Empty);
        });

    [Test]
    public void AuditAccounts_WhenAClientAccountHasMoreThanThePortalRoleOnItsPool_ShouldBlock()
    {
        var snapshot = new ProxmoxAclSnapshot(
        [
            new ProxmoxAclEntry("/pool/alpha", "user", Alpha, "wilco-portail"), new ProxmoxAclEntry("/", "user", Alpha, "PVEAdmin"),
            new ProxmoxAclEntry("/vms/101", "user", Alpha, "wilco-portail"), new ProxmoxAclEntry("/", "user", "admin@pve", "Administrator")
        ], new Dictionary<string, IReadOnlyCollection<string>> { ["wilco-portail"] = ["VM.PowerMgmt", "Sys.Modify"] });

        var issues = ProxmoxIdentityRules.AuditAccounts(snapshot);

        Assert.That(issues.Select(i => (i.Group, i.Kind, i.Detail)), Is.EqualTo(new[]
        {
            (Alpha, ProxmoxGroupIssueKind.ClientRightNotAllowed, "PVEAdmin /"), (Alpha, ProxmoxGroupIssueKind.ClientRightNotAllowed, "wilco-portail /vms/101"),
            ("wilco-portail", ProxmoxGroupIssueKind.ClientRightNotAllowed, "Sys.Modify")
        }));
    }

    // ---- choice of token for a portal action

    private static ChoixJeton Choose(bool active, Emetteur emetteur, params string[] secrets) =>
        JetonEcriture.Choisir(active, emetteur, _ => null, (user, token) => secrets.Contains($"{user}!{token}"));

    [Test]
    public void Choisir_WhenAPortalGestureAndTheClientAccountIsReady_ShouldUseTheClientToken()
    {
        var choice = Choose(true, Portail(), $"{Alpha}!wilco", "wilco-systeme@wilco!wilco");

        Assert.That(choice, Is.EqualTo(new ChoixJeton(SourceJeton.Client, Alpha, "wilco")));
    }

    [Test]
    public void Choisir_WhenAPortalGestureCannotHaveItsClientAccount_ShouldRefuseAndNeverFallBack()
    {
        Assert.Multiple(() =>
        {
            // Identities not active: neither datacenter token nor system account.
            Assert.That(Choose(false, Portail(), $"{Alpha}!wilco").Source, Is.EqualTo(SourceJeton.Refus));
            // Client account without a secret: never wilco-systeme, even if it is ready.
            Assert.That(Choose(true, Portail(), "wilco-systeme@wilco!wilco"), Is.EqualTo(new ChoixJeton(SourceJeton.Refus, Alpha, null)));
            // Order without a client (old core) or client with an unusable name.
            Assert.That(Choose(true, Portail(null), "wilco-systeme@wilco!wilco").Source, Is.EqualTo(SourceJeton.Refus));
            Assert.That(Choose(true, Portail("Alpha Corp"), "wilco-systeme@wilco!wilco").Source, Is.EqualTo(SourceJeton.Refus));
        });
    }

    [Test]
    public void Resoudre_WhenThereIsNoVault_ShouldRefuseAPortalGestureButKeepTheDatacenterTokenForOthers() =>
        Assert.Multiple(() =>
        {
            Assert.That(JetonEcriture.Resoudre(null, Dc, Portail()).Choix.Source, Is.EqualTo(SourceJeton.Refus));
            Assert.That(JetonEcriture.Resoudre(null, Dc, new Emetteur("oid", "a@b", NatureEmetteur.Personne, null, null)).Choix.Source,
                Is.EqualTo(SourceJeton.Datacenter));
        });

    // ---- provisioning token guard: a single ACL write

    [Test]
    public void Autorise_WhenSettingOrRemovingThePortalRoleOfAClientOnAPool_ShouldBeTrue() =>
        Assert.Multiple(() =>
        {
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl",
                [F("path", "/pool/alpha"), F("users", Alpha), F("roles", "wilco-portail"), F("propagate", "1")]), Is.True);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl",
                [F("path", "/pool/alpha"), F("users", Alpha), F("roles", "wilco-portail"), F("delete", "1")]), Is.True);
        });

    [TestCase("/", Alpha, "wilco-portail", "propagate")]
    [TestCase("/vms/101", Alpha, "wilco-portail", "propagate")]
    [TestCase("/pool/labo", Alpha, "wilco-portail", "propagate")]
    [TestCase("/pool/alpha", Alpha, "PVEAdmin", "propagate")]
    [TestCase("/pool/alpha", "jules@example.net@wilco", "wilco-portail", "propagate")]
    [TestCase("/pool/alpha", "wilco-provision@pve", "wilco-portail", "propagate")]
    [TestCase("/pool/alpha", Alpha + "," + "wilco-client-beta@wilco", "wilco-portail", "propagate")]
    [TestCase("/pool/alpha", Alpha, "wilco-portail", "groups")]
    public void Autorise_WhenTheAclIsAnythingElse_ShouldBeFalse(string path, string users, string role, string last) =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl", [F("path", path), F("users", users), F("roles", role), F(last, "1")]), Is.False);

    [Test]
    public void Autorise_WhenAClientAclCarriesAnExtraField_ShouldBeFalse() =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl",
            [F("path", "/pool/alpha"), F("users", Alpha), F("roles", "wilco-portail"), F("propagate", "1"), F("tokens", Alpha + "!wilco")]), Is.False);

    // ---- wishes and contract

    [Test]
    public void Clients_WhenBuildingTheWishes_ShouldTakeOnlyThisDatacenterAndNothingWithoutPortalGestures()
    {
        ProxmoxWishBuilder.ClientAccount[] clients = [new("alpha", Dc, "alpha", true), new("beta", Dc, "beta", false), new("gamma", "dc2", "gamma", true)];

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxWishBuilder.Clients(clients, Dc, true), Is.EqualTo(new[] { Client(), Client("beta", "beta", false) }));
            Assert.That(ProxmoxWishBuilder.Clients(clients, Dc, false), Is.Empty);
        });
    }

    [Test]
    public void Lire_WhenAClientWishCrossesTheTunnel_ShouldKeepItsPoolAndRefuseAMixedWish()
    {
        var souhaits = ProvisionnementDistant.Souhaits([Client()]);

        Assert.Multiple(() =>
        {
            Assert.That(ProvisionnementDistant.Lire(souhaits)!.Single(), Is.EqualTo(Client()));
            Assert.That(ProvisionnementDistant.Lire([souhaits[0] with { Pool = null }]), Is.Null);
            Assert.That(ProvisionnementDistant.Lire([souhaits[0] with { Profil = "AdminInfra" }]), Is.Null);
            Assert.That(ProvisionnementDistant.Lire([new SouhaitIdentite("Entra", "oid", "a@b.c", "AdminInfra", true, null, "alpha")]), Is.Null);
        });
    }

    // ---- setup and Health

    [Test]
    public void Build_WhenThePortalAllowsGestures_ShouldCreateThePortalRoleAndLetTheCreationAccountDelegateIt()
    {
        var portal = IdentityPrep.PortalPrivileges("demarrer,arreter,redemarrer");
        var script = IdentityPrep.Script(IdentityPrep.Build(IdentityPrep.Groups([]), portal));

        Assert.Multiple(() =>
        {
            Assert.That(portal, Is.EqualTo(new[] { "VM.PowerMgmt" }));
            Assert.That(script, Does.Contain("pvesh create /access/roles --roleid wilco-portail --privs VM.PowerMgmt"));
            Assert.That(script, Does.Contain("pvesh set /access/acl --path /pool --users wilco-provision@pve --roles WilcoProvScope --propagate 1"),
                "Permissions.Modify sur /pool : le compte de création pose le rôle des clients");
            Assert.That(IdentityPrep.Script(IdentityPrep.Build(IdentityPrep.Groups([]), IdentityPrep.PortalPrivileges(""))), Does.Not.Contain("wilco-portail"));
        });
    }

    [Test]
    public void PortalPrivileges_WhenEveryGestureIsAllowed_ShouldNeverGiveDatastoreSysSdnOrPermissions()
    {
        var all = IdentityPrep.PortalPrivileges("demarrer,arreter,redemarrer,redemarrerservice,restaurer");

        Assert.Multiple(() =>
        {
            Assert.That(all, Is.EqualTo(new[] { "VM.Allocate", "VM.Backup", "VM.GuestAgent.Unrestricted", "VM.PowerMgmt" }));
            Assert.That(IdentityPrep.PortalPrivilegesMax, Has.None.StartsWith("Datastore.").And.None.StartsWith("Sys.").And.None.StartsWith("SDN.")
                .And.None.EqualTo("Permissions.Modify"));
        });
    }

    [Test]
    public void Missing_WhenReadingTheClientAccounts_ShouldNameTheClientsWhoseGesturesAreRefused()
    {
        (string, string)[] clients = [("alpha", "Alpha SA"), ("beta", "Beta SA")];

        Assert.Multiple(() =>
        {
            Assert.That(PortalAccountsHealthContribution.Missing(clients, new PortalAccountsState(true, true, [Alpha])), Is.EqualTo(new[] { "Beta SA" }));
            Assert.That(PortalAccountsHealthContribution.Missing(clients, new PortalAccountsState(false, true, [Alpha])), Is.EqualTo(new[] { "Alpha SA", "Beta SA" }));
            Assert.That(PortalAccountsHealthContribution.Missing(clients, new PortalAccountsState(true, false, [])), Is.Empty, "avant le premier passage");
        });
    }

    // ---- end to end against the fake Proxmox

    private WebApplication _Pve = null!;
    private FakePveState _State = null!;
    private FakePveOptions _Options = null!;
    private HttpClient _Http = null!;
    private MemoryCoffre _Coffre = null!;
    private RecordingAudit _Audit = null!;
    private ProxmoxAccess _Access = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Options = new FakePveOptions();
        _Pve = FakePveApp.Build(_Options, configure: builder => builder.WebHost.UseTestServer());
        await _Pve.StartAsync();
        _State = _Pve.Services.GetService(typeof(FakePveState)) as FakePveState ?? throw new InvalidOperationException();
        _Http = _Pve.GetTestClient();
        _Http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={_Options.TokenId}={_Options.TokenSecret}");
        _Coffre = new MemoryCoffre();
        _Coffre.Ecrire(CleSecret.DuProvisionnement(Dc), "provision");
        _Audit = new RecordingAudit();
        _Access = new ProxmoxAccess(new TransportProvisionnement(new TestServerTransport(_Http)), TimeSpan.FromSeconds(10));
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Http.Dispose();
        await _Pve.DisposeAsync();
    }

    private Task<ProvisioningReport> RunAsync(params ProxmoxIdentityWish[] wishes) =>
        new ProxmoxIdentityProvisioner(_Coffre, _Audit, new FixedTime(_Now), NullLogger.Instance).RunAsync(Dc, _Access, wishes, 90, CancellationToken.None);

    [Test]
    public async Task RunAsync_WhenAClientArrives_ShouldGiveItsAccountOnlyThePortalRoleOnItsPoolAndKeepItsSecretInTheVault()
    {
        var report = await RunAsync(Client());
        var again = await RunAsync(Client());

        var secret = _State.IdentityTokenSecret(Alpha, "wilco");
        Assert.Multiple(() =>
        {
            Assert.That(_State.IdentityUsers()[Alpha].Groups, Is.Empty);
            Assert.That(_State.IdentityUsers()[Alpha].Tokens, Is.EqualTo(new[] { "wilco" }));
            Assert.That(_State.IdentityAcl(), Is.EqualTo(new[] { ("/pool/alpha", Alpha, "wilco-portail") }));
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, Alpha, "wilco")), Is.EqualTo(secret).And.Not.Null);
            Assert.That(report.Accounts!.Single(a => a.UserId == Alpha).State, Is.EqualTo("ready"));
            Assert.That(again.Changed, Is.False, "second passage : rien à faire");
            Assert.That(_Audit.Entries.Select(e => (e.Kind, e.Success)), Does.Contain((ProxmoxIdentityActionKind.GrantAcl, true)));
        });
    }

    [Test]
    public async Task RunAsync_WhenTheClientPoolChangesThenTheClientLeaves_ShouldMoveTheAclThenRemoveTheAccount()
    {
        await RunAsync(Client());

        await RunAsync(Client(pool: "alpha-2"));
        var moved = _State.IdentityAcl();
        await RunAsync();

        Assert.Multiple(() =>
        {
            Assert.That(moved, Is.EqualTo(new[] { ("/pool/alpha-2", Alpha, "wilco-portail") }));
            Assert.That(_State.IdentityUsers().ContainsKey(Alpha), Is.False);
            Assert.That(_State.IdentityAcl(), Is.Empty);
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, Alpha, "wilco")), Is.Null);
        });
    }

    [Test]
    public async Task RunAsync_WhenSomeoneGaveTheClientAccountMoreRights_ShouldBlockThePass()
    {
        await RunAsync(Client());
        _State.SeedIdentityAcl("/", Alpha, "PVEAdmin");

        var report = await RunAsync(Client());

        Assert.That(report.Blocked.Select(b => (b.Group, b.Kind)), Is.EqualTo(new[] { (Alpha, ProxmoxGroupIssueKind.ClientRightNotAllowed) }));
    }

    // The client's account only acts in its pool: Proxmox refuses the rest (defense in depth, below the veto and the core's judge).
    [Test]
    public async Task ExecuterAsync_WhenThePortalAsksAGestureForItsClient_ShouldRunWithTheClientTokenOnlyInsideItsPool()
    {
        var (own, other) = await TwoVmsAsync();
        await RunAsync(Client());
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var trousseau = new TrousseauCles();
        trousseau.Ajouter("k", cle.ExportSubjectPublicKeyInfo());
        using var connecteur = Connecteur(trousseau);

        var fait = await connecteur.ExecuterAsync(Signer(cle, Portail(), Start(own)), null, CancellationToken.None);
        string? ailleurs = null;
        try
        {
            await connecteur.ExecuterAsync(Signer(cle, Portail(), Start(other)), null, CancellationToken.None);
        }
        catch (ProxmoxTransportException ex)
        {
            ailleurs = $"{ex.ProxmoxStatus} {ex.Details}";
        }

        var sansCompte = await connecteur.ExecuterAsync(Signer(cle, Portail("beta"), Start(own)), null, CancellationToken.None);
        var sansClient = await connecteur.ExecuterAsync(Signer(cle, Portail(null), Start(own)), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(fait.Statut, Is.EqualTo(StatutResultat.Ok), fait.Code);
            Assert.That(fait.Upid, Does.Contain(Alpha + "!wilco"), "la tâche Proxmox porte le compte du client");
            Assert.That(fait.Jeton, Is.EqualTo($"Client {Alpha}!wilco"));
            Assert.That(ailleurs, Does.StartWith("403").And.Contain("VM.PowerMgmt"), "VM hors du pool du client : refusée par Proxmox");
            Assert.That(sansCompte.Code, Is.EqualTo(CodesVeto.IdentiteAbsente));
            Assert.That(sansClient.Code, Is.EqualTo(nameof(CodeRefus.HorsPortail)));
        });
    }

    // Remote connector: a core taken over may create a client on any pool; only the pools written on the connector's machine are reachable.
    [TestCase("alpha", true)]
    [TestCase("beta", false)]
    [TestCase("", false)]
    public async Task ExecuterAsync_WhenTheConnectorKeepsItsListOfClientPools_ShouldRefuseAVmOutsideIt(string pools, bool allowed)
    {
        var (own, _) = await TwoVmsAsync();
        await RunAsync(Client());
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var trousseau = new TrousseauCles();
        trousseau.Ajouter("k", cle.ExportSubjectPublicKeyInfo());
        using var connecteur = Connecteur(trousseau, _ => pools.Split(',', StringSplitOptions.RemoveEmptyEntries));

        var resultat = await connecteur.ExecuterAsync(Signer(cle, Portail(), Start(own)), null, CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(allowed ? null : CodesVeto.PortailRefuse));
    }

    [TestCase(null, "")]
    [TestCase("demarrer", "demarrer")]
    public void GetText_WhenThePortalActionsAreNotWrittenOnTheRemoteConnector_ShouldGiveNone(string? written, string expected) =>
        Assert.That(new Wilco.Connecteur.Host.ReglagesHote(new Dictionary<string, string?> { [PortailSettings.AllowedGestures.Key] = written })
            .GetText(PortailSettings.AllowedGestures), Is.EqualTo(expected));

    [Test]
    public async Task ExecuterAsync_WhenAPersonOrderNamesAClient_ShouldRefuseIt()
    {
        var (own, _) = await TwoVmsAsync();
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var trousseau = new TrousseauCles();
        trousseau.Ajouter("k", cle.ExportSubjectPublicKeyInfo());

        using var connecteur = Connecteur(trousseau);
        var resultat = await connecteur.ExecuterAsync(Signer(cle, new Emetteur("oid", "a@b.c", NatureEmetteur.Personne, null, null, "alpha"), Start(own)),
            null, CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(nameof(CodeRefus.HorsPortail)));
    }

    /// <summary>Two running QEMU VMs of the fake cluster (the action is a restart): the first put in pool "alpha", the second in "beta".</summary>
    private async Task<((string Node, int VmId) Own, (string Node, int VmId) Other)> TwoVmsAsync()
    {
        var transport = new TestServerTransport(_Http);
        var t = TimeSpan.FromSeconds(10);
        var vms = (await transport.SendAsync(HttpMethod.Get, "cluster/resources?type=vm", null, null, t, default)).GetProperty("data").EnumerateArray()
            .Where(v => v.GetProperty("type").GetString() == "qemu" && v.GetProperty("status").GetString() == "running" && (!v.TryGetProperty("template", out var tpl) || tpl.ToString() is "0" or "False"))
            .Select(v => (Node: v.GetProperty("node").GetString()!, VmId: v.GetProperty("vmid").GetInt32())).Take(2).ToList();
        foreach (var (pool, vm) in new[] { ("alpha", vms[0]), ("beta", vms[1]) })
        {
            await transport.SendAsync(HttpMethod.Post, "pools", [F("poolid", pool)], null, t, default);
            await transport.SendAsync(HttpMethod.Put, "pools/" + pool, [F("vms", vm.VmId.ToString(CultureInfo.InvariantCulture)), F("allow-move", "1")], null, t, default);
        }

        return (vms[0], vms[1]);
    }

    private static Geste Start((string Node, int VmId) vm) =>
        new(GestesVm.Redemarrer, [new(GestesVm.Noeud, vm.Node), new(GestesVm.VmId, vm.VmId.ToString(CultureInfo.InvariantCulture))]);

    private static EnveloppeSignee Signer(ECDsa cle, Emetteur emetteur, CorpsOrdre corps)
    {
        var now = DateTimeOffset.UtcNow;
        return new SignataireOrdres("k", cle).Signer(new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", Dc, emetteur, null,
            corps));
    }

    private ConnecteurLocal Connecteur(TrousseauCles trousseau, Func<string, IReadOnlyCollection<string>>? pools = null)
    {
        var reglages = Substitute.For<ISettingsService>();
        reglages.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        reglages.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        reglages.GetText(PortailSettings.AllowedGestures).Returns("demarrer,arreter,redemarrer");
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => _Pve.GetTestServer().CreateHandler());
        var connecteur = new ConnecteurLocal("local", trousseau, handlers, new ArmementCoeur(new ArmingService(TimeProvider.System, reglages),
            Substitute.For<ITokenArmingGrants>(), Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), null), reglages,
            TimeProvider.System, NullLogger.Instance, coffre: _Coffre, poolsClients: pools);
        connecteur.Ouvrir(ProxmoxConnection.From(TestData.Datacenter(Dc) with { TokenId = _Options.TokenId, TokenSecret = _Options.TokenSecret }));
        return connecteur;
    }

    private sealed class MemoryCoffre : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Secrets = new(StringComparer.Ordinal);

        public string? Lire(CleSecret cle) => _Secrets.GetValueOrDefault(cle.Texte);

        public void Ecrire(CleSecret cle, string valeur) => _Secrets[cle.Texte] = valeur;

        public bool Effacer(CleSecret cle) => _Secrets.Remove(cle.Texte);
    }

    private sealed class RecordingAudit : IIdentityAudit
    {
        public List<IdentityAuditEntry> Entries { get; } = [];

        public Task RecordAsync(IdentityAuditEntry entry, CancellationToken ct)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestServerTransport(HttpClient http) : IProxmoxTransport
    {
        public async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(method, "/api2/json/" + path.TrimStart('/'));
            if (form is not null && method != HttpMethod.Get)
                request.Content = new FormUrlEncodedContent(form.Where(kv => kv.Value is not null).Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value!)));
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase} {text}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => throw new NotSupportedException();
    }
}
