using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     Provisioning of Proxmox identities, end to end against the fake Proxmox in the real PVE 9 format: users and tokens
///     created, secrets in the vault, departures, suspicious groups, real Proxmox refusals, audit of every action.
/// </summary>
[TestFixture]
public sealed class ProxmoxIdentityProvisionerTests
{
    private const string Dc = "dc1";
    private static readonly DateTimeOffset _now = new(2026, 11, 3, 9, 0, 0, TimeSpan.Zero);

    private WebApplication _Pve = null!;
    private FakePveState _State = null!;
    private HttpClient _Http = null!;
    private MemoryCoffre _Coffre = null!;
    private RecordingAudit _Audit = null!;
    private ProxmoxIdentityProvisioner _Provisioner = null!;
    private ProxmoxAccess _Access = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        var options = new FakePveOptions();
        _Pve = FakePveApp.Build(options, configure: builder => builder.WebHost.UseTestServer());
        await _Pve.StartAsync();
        _State = _Pve.Services.GetService(typeof(FakePveState)) as FakePveState ?? throw new InvalidOperationException();
        _Http = _Pve.GetTestClient();
        _Http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={options.TokenId}={options.TokenSecret}");
        _Coffre = new MemoryCoffre();
        _Audit = new RecordingAudit();
        _Provisioner = new ProxmoxIdentityProvisioner(_Coffre, _Audit, new FixedTime(_now), NullLogger.Instance);
        _Access = new ProxmoxAccess(new TransportProvisionnement(new TestServerTransport(_Http)), TimeSpan.FromSeconds(10));
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Http.Dispose();
        await _Pve.DisposeAsync();
    }

    private static ProxmoxIdentityWish Wish(string oid, string upn, string? profile = "OperateurInfra", bool active = true) =>
        new(ProxmoxPersonKind.Entra, oid, upn, profile, active);

    private Task<ProvisioningReport> RunAsync(params ProxmoxIdentityWish[] wishes) => _Provisioner.RunAsync(Dc, _Access, wishes, 90, CancellationToken.None);

    // Invariant 6: the person → Proxmox user link is only set to the user that person owns.
    [Test]
    public async Task RunAsync_WhenAPersonHasAPrincipal_ShouldLinkItOnlyToTheUserSheOwns()
    {
        await RunAsync(Wish("oid-1", "jules@example.net") with { Principal = "oid-1" });

        await RunAsync(Wish("oid-1", "jules@example.net") with { Principal = "oid-1" }, Wish("oid-2", "JULES@example.net") with { Principal = "oid-2" });

        Assert.Multiple(() =>
        {
            Assert.That(_Coffre.Lire(CleSecret.DuLien(Dc, "oid-1")), Is.EqualTo("jules@example.net@wilco"));
            Assert.That(_Coffre.Lire(CleSecret.DuLien(Dc, "oid-2")), Is.Null, "nom pris par une autre personne : jamais lié");
        });
    }

    [Test]
    public async Task RunAsync_WhenAPersonLeaves_ShouldRemoveHerLink()
    {
        await RunAsync(Wish("oid-1", "jules@example.net") with { Principal = "oid-1" });

        await RunAsync(Wish("oid-1", "jules@example.net", active: false) with { Principal = "oid-1" });

        Assert.That(_Coffre.Lire(CleSecret.DuLien(Dc, "oid-1")), Is.Null);
    }

    [Test]
    public async Task RunAsync_WhenAMemberIsNew_ShouldCreateUserInItsGroupAndBothTokensWithTheirSecretsInTheVaultOnly()
    {
        var report = await RunAsync(Wish("oid-1", "jules@example.net"));

        var users = _State.IdentityUsers();
        var secret = _State.IdentityTokenSecret("jules@example.net@wilco", "wilco");
        Assert.Multiple(() =>
        {
            Assert.That(report with { Accounts = null }, Is.EqualTo(new ProvisioningReport(3, 0, 0, 0, 0, 0, [], true)));
            Assert.That(users["jules@example.net@wilco"].Groups, Is.EqualTo(new[] { "wilco-operateur-infra" }));
            Assert.That(users["jules@example.net@wilco"].Tokens, Is.EqualTo(new[] { "auto", "wilco" }));
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco")), Is.EqualTo(secret));
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "auto")), Is.Not.Null.And.Not.EqualTo(secret));
            // Invariant 10: the secret is neither in the audit nor in a message.
            Assert.That(string.Join('\n', _Audit.Entries.Select(e => e.ToString())), Does.Not.Contain(secret));
            Assert.That(_Audit.Entries.Select(e => (e.Kind, e.TokenName, e.Success)), Is.EqualTo(new[]
            {
                (ProxmoxIdentityActionKind.CreateUser, (string?)null, true), (ProxmoxIdentityActionKind.CreateToken, "wilco", true),
                (ProxmoxIdentityActionKind.CreateToken, "auto", true)
            }));
        });
    }

    [Test]
    public async Task RunAsync_WhenRunTwice_ShouldChangeNothingTheSecondTime()
    {
        await RunAsync(Wish("oid-1", "jules@example.net"));
        var secret = _Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco"));
        _Audit.Entries.Clear();

        var report = await RunAsync(Wish("oid-1", "jules@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Changed, Is.False);
            Assert.That(_Audit.Entries, Is.Empty);
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco")), Is.EqualTo(secret));
        });
    }

    // Switch of the datacenter to a VM's connector, then rollback: each vault redoes the tokens for which it does not have
    // a valid secret, the other vault is never read.
    [Test]
    public async Task RunAsync_WhenDatacenterMovesToAnotherConnectorAndBack_ShouldGiveEachVaultTheLiveSecrets()
    {
        var vm = new MemoryCoffre();
        var versVm = new ProxmoxIdentityProvisioner(vm, _Audit, new FixedTime(_now.AddHours(1)), NullLogger.Instance);
        var retour = new ProxmoxIdentityProvisioner(_Coffre, _Audit, new FixedTime(_now.AddHours(2)), NullLogger.Instance);
        await RunAsync(Wish("oid-1", "jules@example.net"));
        // Core vault from an earlier version: end dates not recorded; the next pass takes them back from Proxmox.
        foreach (var jeton in new[] { "wilco", "auto" })
            _Coffre.Effacer(CleSecret.DeLaFinDuJeton(Dc, "jules@example.net@wilco", jeton));
        await RunAsync(Wish("oid-1", "jules@example.net"));

        await versVm.RunAsync(Dc, _Access, [Wish("oid-1", "jules@example.net")], 90, CancellationToken.None);
        var surVm = vm.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco"));
        var vu = _State.IdentityTokenSecret("jules@example.net@wilco", "wilco");
        await retour.RunAsync(Dc, _Access, [Wish("oid-1", "jules@example.net")], 90, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(surVm, Is.EqualTo(vu), "VM : jeton refait, secret au coffre de la VM");
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco")),
                Is.EqualTo(_State.IdentityTokenSecret("jules@example.net@wilco", "wilco")).And.Not.EqualTo(vu), "retour : secret du cœur refait");
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "auto")),
                Is.EqualTo(_State.IdentityTokenSecret("jules@example.net@wilco", "auto")));
        });
    }

    [Test]
    public async Task RunAsync_WhenProfileChanges_ShouldMoveToTheNewGroupWithoutNewSecret()
    {
        await RunAsync(Wish("oid-1", "jules@example.net", "OperateurInfra"));
        var secret = _Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco"));

        var report = await RunAsync(Wish("oid-1", "jules@example.net", "LectureInfra"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Updated, Is.EqualTo(1));
            Assert.That(_State.IdentityUsers()["jules@example.net@wilco"].Groups, Is.EqualTo(new[] { "wilco-lecture-infra" }));
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco")), Is.EqualTo(secret));
        });
    }

    [Test]
    public async Task RunAsync_WhenAMemberLeaves_ShouldDeleteTokensThenUserAndClearTheVault()
    {
        await RunAsync(Wish("oid-1", "jules@example.net"), Wish("oid-2", "anne@example.net"));

        var report = await RunAsync(Wish("oid-2", "anne@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Deleted, Is.EqualTo(3));
            Assert.That(_State.IdentityUsers().Keys, Is.EqualTo(new[] { "anne@example.net@wilco" }));
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco")), Is.Null);
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "auto")), Is.Null);
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "anne@example.net@wilco", "wilco")), Is.Not.Null);
            Assert.That(_Audit.Entries.Where(e => !e.Success), Is.Empty);
        });
    }

    [Test]
    public async Task RunAsync_WhenAGroupCarriesAdministrator_ShouldBlockEverythingAndAuditIt()
    {
        _State.SeedIdentityGroup("wilco-trop-large", "Administrator");

        var report = await RunAsync(Wish("oid-1", "jules@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Ran, Is.False);
            Assert.That(report.Blocked.Select(i => i.Kind), Does.Contain(ProxmoxGroupIssueKind.ForbiddenPrivilege));
            Assert.That(_State.IdentityUsers(), Is.Empty);
            Assert.That(_Audit.Entries.Single(e => e.Kind == ProxmoxIdentityActionKind.Refuse && e.Reason!.Contains("Administrator", StringComparison.Ordinal)).Success, Is.False);
        });
    }

    [Test]
    public async Task RunAsync_WhenAGroupHasAMemberOutsideTheRealm_ShouldBlock()
    {
        _State.SeedIdentityGroup("wilco-melange", "PVEAuditor", "intrus@pve");

        var report = await RunAsync(Wish("oid-1", "jules@example.net"));

        Assert.That(report.Blocked.Select(i => i.Kind), Is.EqualTo(new[] { ProxmoxGroupIssueKind.ForeignMember }));
    }

    [Test]
    public async Task RunAsync_WhenAGroupIsDoubtful_ShouldStillRemoveWhoLeavesButGiveNoRight()
    {
        await RunAsync(Wish("oid-1", "jules@example.net"), Wish("oid-2", "anne@example.net"));
        _State.SeedIdentityGroup("wilco-melange", "PVEAuditor", "intrus@pve");
        _Audit.Entries.Clear();

        var report = await RunAsync(Wish("oid-2", "anne@example.net"), Wish("oid-3", "marc@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(_State.IdentityUsers().Keys, Is.EqualTo(new[] { "anne@example.net@wilco" }), "le départ passe, l'arrivée attend");
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco")), Is.Null);
            Assert.That((report.Created, report.Deleted, report.Failed, report.Ran), Is.EqualTo((0, 3, 0, false)));
            Assert.That(report.Blocked.Select(i => i.Kind), Is.EqualTo(new[] { ProxmoxGroupIssueKind.ForeignMember }), "le refus reste visible");
            Assert.That(_Audit.Entries.Single(e => !e.Success).UserId, Is.EqualTo("wilco-melange"));
        });
    }

    // A renewal or a new UPN removes the old one to give the new one: what gives is blocked, so the person keeps what they have.
    [Test]
    public async Task RunAsync_WhenAGroupIsDoubtfulDuringARenewalOrANewUpn_ShouldKeepTheTokensAndTheUserInPlace()
    {
        await RunAsync(Wish("oid-1", "jules@example.net") with { Principal = "p-jules" }, Wish("oid-2", "anne@example.net"));
        _State.SeedIdentityGroup("wilco-melange", "PVEAuditor", "intrus@pve");
        var secret = _Coffre.Lire(CleSecret.DeLaPersonne(Dc, "anne@example.net@wilco", "wilco"));
        var later = new ProxmoxIdentityProvisioner(_Coffre, _Audit, new FixedTime(_now.AddDays(80)), NullLogger.Instance);

        var report = await later.RunAsync(Dc, _Access, [Wish("oid-1", "jules.petit@example.net") with { Principal = "p-jules" }, Wish("oid-2", "anne@example.net")], 90,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(report.Changed, Is.False);
            Assert.That(_Coffre.Lire(CleSecret.DuLien(Dc, "p-jules")), Is.EqualTo("jules@example.net@wilco"), "ses écritures continuent");
            Assert.That(_State.IdentityUsers().Keys, Is.EquivalentTo(new[] { "anne@example.net@wilco", "jules@example.net@wilco" }));
            Assert.That(_State.IdentityUsers()["jules@example.net@wilco"].Tokens, Has.Count.EqualTo(2));
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "anne@example.net@wilco", "wilco")), Is.EqualTo(secret).And.Not.Null);
        });
    }

    [Test]
    public async Task RunAsync_WhenTheProfileHasNoGroupOnProxmox_ShouldFailAndAuditWithoutCreatingAnything()
    {
        var report = await RunAsync(Wish("oid-1", "jules@example.net", "RolePersonnalise"), Wish("oid-2", "anne@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Failed, Is.EqualTo(1));
            Assert.That(report.Skipped, Is.EqualTo(2));
            Assert.That(_State.IdentityUsers().Keys, Is.EqualTo(new[] { "anne@example.net@wilco" }));
            Assert.That(_Audit.Entries.Single(e => !e.Success).UserId, Is.EqualTo("jules@example.net@wilco"));
        });
    }

    [Test]
    public async Task RunAsync_WhenTheVaultRefusesTheSecret_ShouldDeleteTheTokenJustCreated()
    {
        _Coffre.FailWrites = true;

        var report = await RunAsync(Wish("oid-1", "jules@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Failed, Is.EqualTo(1));
            Assert.That(_State.IdentityUsers()["jules@example.net@wilco"].Tokens, Is.Empty);
            Assert.That(_Audit.Entries.Count(e => !e.Success), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RunAsync_WhenTwoPeopleClaimTheSameLogin_ShouldRefuseAndAuditWithoutWriting()
    {
        var report = await RunAsync(Wish("oid-1", "jules@example.net"), Wish("oid-2", "JULES@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Refused, Is.EqualTo(1));
            Assert.That(_State.IdentityUsers().Keys, Is.EqualTo(new[] { "jules@example.net@wilco" }));
            Assert.That(_Audit.Entries.Single(e => e.Kind == ProxmoxIdentityActionKind.Refuse).Success, Is.False);
        });
    }

    // ---- real Proxmox refusals, as the fake Proxmox returns them

    [Test]
    public async Task FakePve_WhenProvisioningTokenAsksForWhatItMayNot_ShouldAnswer403LikeTheLab()
    {
        var transport = new TestServerTransport(_Http);
        var t = TimeSpan.FromSeconds(5);
        var realm = await Assert.ThrowsAsync<HttpRequestException>(() => transport.SendAsync(HttpMethod.Post, "access/users", [new("userid", "x@pve"), new("groups", "wilco-admin-infra")], null, t, default));
        var group = await Assert.ThrowsAsync<HttpRequestException>(() => transport.SendAsync(HttpMethod.Post, "access/users", [new("userid", "x@wilco"), new("groups", "admins")], null, t, default));
        var acl = await Assert.ThrowsAsync<HttpRequestException>(() => transport.SendAsync(HttpMethod.Put, "access/acl", [new("path", "/"), new("roles", "Administrator")], null, t, default));
        Assert.Multiple(() =>
        {
            Assert.That(realm!.Message, Does.Contain("403").And.Contain("Realm.AllocateUser"));
            Assert.That(group!.Message, Does.Contain("403").And.Contain("User.Modify"));
            Assert.That(acl!.Message, Does.Contain("403").And.Contain("Permissions.Modify"));
        });
    }

    [Test]
    public async Task FakePve_WhenDisablingAWilcoUser_ShouldBeRefusedSoALeaverIsDeleted()
    {
        await RunAsync(Wish("oid-1", "jules@example.net"));
        var transport = new TestServerTransport(_Http);

        var disable = await Assert.ThrowsAsync<HttpRequestException>(() => transport.SendAsync(HttpMethod.Put, "access/users/jules%40example.net%40wilco", [new("enable", "0")], null, TimeSpan.FromSeconds(5), default));

        Assert.That(disable!.Message, Does.Contain("403").And.Contain("User.Modify"));
    }

    // ---- assumed accounts, rotation

    private static readonly string[] _AssumedUsers = ["wilco-labo@wilco", "wilco-modeles@wilco", "wilco-systeme@wilco"];

    [Test]
    public async Task RunAsync_WhenAssumedAccountsAreWanted_ShouldCreateEachWithOneTokenThatTheSystemWriteUses()
    {
        var report = await RunAsync([.. ProxmoxIdentityRules.AssumedWishes()]);

        _Coffre.Ecrire(CleSecret.DuProvisionnement(Dc), "jeton-de-provisionnement"); // provisioning active on this datacenter
        var users = _State.IdentityUsers();
        var emetteur = new Wilco.Contrats.Emetteur("system:labo", "system:labo", Wilco.Contrats.NatureEmetteur.Systeme, null, null);
        var (choix, secret) = JetonEcriture.Resoudre(_Coffre, Dc, emetteur);
        Assert.Multiple(() =>
        {
            Assert.That(report.Created, Is.EqualTo(6));
            Assert.That(users.Keys, Is.EquivalentTo(_AssumedUsers));
            Assert.That(users["wilco-labo@wilco"].Groups, Is.EqualTo(new[] { "wilco-labo" }));
            Assert.That(users.Values.SelectMany(u => u.Tokens), Is.All.EqualTo("wilco"));
            Assert.That(choix, Is.EqualTo(new ChoixJeton(SourceJeton.Assume, "wilco-labo@wilco", "wilco")));
            Assert.That(secret, Is.EqualTo(_State.IdentityTokenSecret("wilco-labo@wilco", "wilco")));
        });
    }

    [Test]
    public async Task RunAsync_WhenAnAssumedGroupIsMissing_ShouldSkipThatAccountWithoutFailureOrAuditLine()
    {
        _State.RemoveIdentityGroup("wilco-modeles");

        var report = await RunAsync([.. ProxmoxIdentityRules.AssumedWishes()]);

        Assert.Multiple(() =>
        {
            Assert.That(report.Failed, Is.Zero);
            Assert.That(report.Skipped, Is.EqualTo(2), "le compte et son jeton");
            Assert.That(_State.IdentityUsers().Keys, Is.EquivalentTo(new[] { "wilco-labo@wilco", "wilco-systeme@wilco" }));
            Assert.That(_Audit.Entries.Where(e => !e.Success), Is.Empty);
        });
    }

    [Test]
    public async Task RunAsync_WhenAssumedAccountsAreWantedWithPeople_ShouldNeverLinkAPersonToAnAssumedAccount()
    {
        await RunAsync([Wish("oid-1", "jules@example.net") with { Principal = "oid-1" }, .. ProxmoxIdentityRules.AssumedWishes()]);

        Assert.That(_Coffre.Lire(CleSecret.DuLien(Dc, "oid-1")), Is.EqualTo("jules@example.net@wilco"));
    }

    [Test]
    public async Task RunAsync_WhenTokensAreCloseToTheirEnd_ShouldRenewThemWithNewSecretsAndKeepTheUser()
    {
        await RunAsync(Wish("oid-1", "jules@example.net"));
        var before = _Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco"));
        _Audit.Entries.Clear();
        var later = new ProxmoxIdentityProvisioner(_Coffre, _Audit, new FixedTime(_now.AddDays(80)), NullLogger.Instance);

        var report = await later.RunAsync(Dc, _Access, [Wish("oid-1", "jules@example.net")], 90, CancellationToken.None);

        var after = _Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco"));
        Assert.Multiple(() =>
        {
            Assert.That(report.Failed, Is.Zero);
            Assert.That(report.Created, Is.EqualTo(2));
            Assert.That(report.Deleted, Is.EqualTo(2));
            Assert.That(after, Is.Not.Null.And.Not.EqualTo(before));
            Assert.That(after, Is.EqualTo(_State.IdentityTokenSecret("jules@example.net@wilco", "wilco")));
            Assert.That(_State.IdentityUsers()["jules@example.net@wilco"].Tokens, Is.EqualTo(new[] { "auto", "wilco" }));
            Assert.That(_Audit.Entries.Count(e => e.Kind == ProxmoxIdentityActionKind.CreateUser), Is.Zero, "l'utilisateur n'est pas recréé");
        });
    }

    // ---- departures and scheduled tasks

    private sealed class RecordingDepartures : IIdentityDepartures
    {
        public List<(string Datacenter, string Principal)> Calls { get; } = [];

        public Task DepartedAsync(string datacenterId, string principal, CancellationToken ct)
        {
            Calls.Add((datacenterId, principal));
            return Task.CompletedTask;
        }
    }

    private ProxmoxIdentityProvisioner WithDepartures(RecordingDepartures departures) => new(_Coffre, _Audit, new FixedTime(_now), NullLogger.Instance, departures);

    private static ProxmoxIdentityWish Person(string oid, string upn, string? profile = "OperateurInfra", bool active = true) =>
        Wish(oid, upn, profile, active) with { Principal = oid };

    [Test]
    public async Task RunAsync_WhenAPersonLeaves_ShouldStopHerScheduledTasksOnThatDatacenter()
    {
        var departures = new RecordingDepartures();
        await WithDepartures(departures).RunAsync(Dc, _Access, [Person("oid-1", "jules@example.net")], 90, CancellationToken.None);

        await WithDepartures(departures).RunAsync(Dc, _Access, [Person("oid-1", "jules@example.net", active: false)], 90, CancellationToken.None);

        Assert.That(departures.Calls, Is.EqualTo(new[] { (Dc, "oid-1") }));
    }

    [Test]
    public async Task RunAsync_WhenAPersonLosesAllHerRights_ShouldStopHerScheduledTasks()
    {
        var departures = new RecordingDepartures();
        await WithDepartures(departures).RunAsync(Dc, _Access, [Person("oid-1", "jules@example.net")], 90, CancellationToken.None);

        await WithDepartures(departures).RunAsync(Dc, _Access, [Person("oid-1", "jules@example.net", profile: null)], 90, CancellationToken.None);

        Assert.That(departures.Calls, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task RunAsync_WhenAPersonChangesProfileOrUpn_ShouldKeepHerScheduledTasks()
    {
        var departures = new RecordingDepartures();
        await WithDepartures(departures).RunAsync(Dc, _Access, [Person("oid-1", "jules@example.net")], 90, CancellationToken.None);

        await WithDepartures(departures).RunAsync(Dc, _Access, [Person("oid-1", "jules@example.net", "LectureInfra")], 90, CancellationToken.None);
        await WithDepartures(departures).RunAsync(Dc, _Access, [Person("oid-1", "jean-marc@example.net", "LectureInfra")], 90, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(departures.Calls, Is.Empty, "changement de profil ou d'UPN : la personne garde une identité");
            Assert.That(_State.IdentityUsers().Keys, Is.EqualTo(new[] { "jean-marc@example.net@wilco" }));
        });
    }

    [Test]
    public async Task RunAsync_WhenALocalAccountIsDeleted_ShouldStopItsScheduledTasks()
    {
        var departures = new RecordingDepartures();
        var local = new ProxmoxIdentityWish(ProxmoxPersonKind.Local, "42", "alice", "OperateurInfra", true, "user:42");
        await WithDepartures(departures).RunAsync(Dc, _Access, [local], 90, CancellationToken.None);

        await WithDepartures(departures).RunAsync(Dc, _Access, [], 90, CancellationToken.None);

        Assert.That(departures.Calls, Is.EqualTo(new[] { (Dc, "user:42") }));
    }

    [Test]
    public async Task RunAsync_WhenAnAssumedAccountIsNoLongerListed_ShouldNeverCountItAsADeparture()
    {
        var departures = new RecordingDepartures();
        await WithDepartures(departures).RunAsync(Dc, _Access, [.. ProxmoxIdentityRules.AssumedWishes()], 90, CancellationToken.None);

        await WithDepartures(departures).RunAsync(Dc, _Access, [], 90, CancellationToken.None);

        Assert.That(departures.Calls, Is.Empty);
    }

    // "Proxmox identities" block: "Stop and delete" removes all of Wilco's accounts, secrets included, even if a group is doubtful.
    [Test]
    public async Task RunAsync_WhenPurging_ShouldRemoveEveryAccountAndItsSecretsDespiteADoubtfulGroup()
    {
        await RunAsync(Wish("oid-1", "jules@example.net"), Wish("oid-2", "anne@example.net"));
        _State.SeedIdentityGroup("wilco-melange", "PVEAuditor", "intrus@pve");

        var report = await _Provisioner.RunAsync(Dc, _Access, [], 1, CancellationToken.None, purge: true);

        Assert.Multiple(() =>
        {
            Assert.That(report, Has.Property(nameof(ProvisioningReport.Ran)).True.And.Property(nameof(ProvisioningReport.Failed)).Zero);
            Assert.That(_State.IdentityUsers(), Is.Empty);
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, "jules@example.net@wilco", "wilco")), Is.Null);
            Assert.That(report.Accounts!.Select(a => a.State).Distinct(), Is.EqualTo(new[] { "removed" }));
        });
    }

    // The block reads its rows from the report: ready with the token's end date, removed for a departure, never a secret.
    [Test]
    public async Task RunAsync_WhenAPassEnds_ShouldReportEachAccountWithItsStateAndTokenEnd()
    {
        await RunAsync(Wish("oid-1", "jules@example.net"), Wish("oid-2", "anne@example.net"));

        var report = await RunAsync(Wish("oid-1", "jules@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(report.Accounts!.Single(a => a.Owner == "oid-1"), Has.Property(nameof(ProvisionedAccount.State)).EqualTo("ready")
                .And.Property(nameof(ProvisionedAccount.Group)).EqualTo("wilco-operateur-infra")
                .And.Property(nameof(ProvisionedAccount.TokenExpire)).GreaterThan(_now.ToUnixTimeSeconds()));
            Assert.That(report.Accounts!.Single(a => a.Owner == "oid-2").State, Is.EqualTo("removed"));
        });
    }

    // ---- aides

    private sealed class MemoryCoffre : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Secrets = new(StringComparer.Ordinal);
        public bool FailWrites { get; set; }
        public string? Lire(CleSecret cle) => _Secrets.GetValueOrDefault(cle.Texte);

        public void Ecrire(CleSecret cle, string valeur)
        {
            if (FailWrites)
                throw new IOException("coffre plein");
            _Secrets[cle.Texte] = valeur;
        }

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

    /// <summary>Transport to the in-memory hosted fake Proxmox (no entry nodes or TLS); an error response throws an exception with its code and reason.</summary>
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
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => throw new NotSupportedException();
    }
}
