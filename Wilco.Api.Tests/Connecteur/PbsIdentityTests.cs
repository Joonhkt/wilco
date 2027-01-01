using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     PBS identities, as for Proxmox: one PBS account
///     per person, PBS rights derived from wilco rights, technical account, the person's token for every write, refusal without identity.
/// </summary>
[TestFixture]
public sealed class PbsIdentityTests
{
    private const string Server = "pbs1";
    private const string Alice = "wilco~alice@example.net@pbs";

    private static readonly PbsLink[] _Links =
    [
        new("dc1", Server, "backups", "paris"),
        new("dc2", Server, "backups", ""),
        new("dc1", "pbs2", "other", "paris")
    ];

    private static AccessGrant G(ScopeType scope, string? id, string capability = Capabilities.PbsOperate) => new(capability, scope, id, null);

    // ------------------------------------------------------------------ droits voulus

    [Test]
    public void Acl_WhenOperateIsGivenOnEverythingOrOnTheServer_ShouldGiveAdminOnRoot()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsIdentityRules.Acl([G(ScopeType.All, null)], Server, _Links), Is.EqualTo(new[] { new PbsAclEntry("/", "Admin", true) }));
            Assert.That(PbsIdentityRules.Acl([G(ScopeType.PbsServer, Server)], Server, _Links), Is.EqualTo(new[] { new PbsAclEntry("/", "Admin", true) }));
            Assert.That(PbsIdentityRules.Acl([G(ScopeType.PbsServer, "pbs2")], Server, _Links), Is.Empty);
        });
    }

    [Test]
    public void Acl_WhenADatastoreOrANamespaceIsAMember_ShouldGiveDatastoreAdminOnItsPathOnly()
    {
        var acl = PbsIdentityRules.Acl([G(ScopeType.Datastore, "pbs1/backups/lyon"), G(ScopeType.Datastore, "pbs1/archive"), G(ScopeType.Datastore, "pbs2/x")], Server, []);

        Assert.That(acl, Is.EqualTo(new[]
        {
            new PbsAclEntry("/datastore/archive", "DatastoreAdmin", true), new PbsAclEntry("/datastore/backups/lyon", "DatastoreAdmin", true)
        }));
    }

    [Test]
    public void Acl_WhenGivenOnAWholeDatacenter_ShouldGiveItsStorageNamespaceAndTheRootWithoutPropagation()
    {
        var acl = PbsIdentityRules.Acl([G(ScopeType.Datacenter, "dc1"), G(ScopeType.Datacenter, "dc2")], Server, _Links);

        Assert.That(acl, Is.EqualTo(new[]
        {
            new PbsAclEntry("/datastore/backups", "DatastoreAdmin", false), new PbsAclEntry("/datastore/backups/paris", "DatastoreAdmin", true)
        }));
    }

    [Test]
    public void Acl_WhenThePersonOnlyReadsOrIsBlocked_ShouldGiveNothing()
    {
        var blocked = AccessRules.Grants([
            new AssignmentDto { PrincipalId = "p", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All },
            new AssignmentDto { PrincipalId = "p", Profile = Profiles.Bloque, ScopeType = ScopeType.All }
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(PbsIdentityRules.Acl([G(ScopeType.All, null, Capabilities.Pbs)], Server, _Links), Is.Empty);
            Assert.That(PbsIdentityRules.Acl(blocked, Server, _Links), Is.Empty);
        });
    }

    [Test]
    public void Acl_WhenTheServerIsInANestedObjectGroup_ShouldGiveAdminOnRoot()
    {
        var groups = new Dictionary<string, ObjectGroupDto>
        {
            ["outer"] = new() { Id = "outer", Name = "Sauvegardes", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Group, Id = "inner" }] },
            ["inner"] = new() { Id = "inner", Name = "PBS", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.PbsServer, Id = Server, Label = "pbs1" }] }
        };
        var roles = new Dictionary<string, IReadOnlyList<string>> { ["r"] = [Capabilities.Pbs, Capabilities.PbsOperate] };
        var grants = AccessRules.Grants([new AssignmentDto { PrincipalId = "p", Profile = "r", ScopeType = ScopeType.Group, ScopeId = "outer" }], roles, groups);

        Assert.That(PbsIdentityRules.Acl(grants, Server, _Links), Is.EqualTo(new[] { new PbsAclEntry("/", "Admin", true) }));
    }

    [Test]
    public void Acl_WhenANameIsNotAPbsName_ShouldDropIt()
    {
        Assert.That(PbsIdentityRules.Acl([G(ScopeType.Datastore, "pbs1/../etc"), G(ScopeType.Datastore, "pbs1/a b")], Server, []), Is.Empty);
    }

    [Test]
    public void Normalize_WhenAPropagatedParentHoldsTheSameRole_ShouldDropTheChild()
    {
        var entries = PbsIdentityRules.Normalize([
            new PbsAclEntry("/datastore/b", "DatastoreAdmin", true), new PbsAclEntry("/datastore/b/paris", "DatastoreAdmin", true),
            new PbsAclEntry("/datastore/b", "DatastoreAdmin", false)
        ]);

        Assert.That(entries, Is.EqualTo(new[] { new PbsAclEntry("/datastore/b", "DatastoreAdmin", true) }));
    }

    // ------------------------------------------------------------------ noms, souhait

    [Test]
    public void UserId_WhenThePersonComesFromEachSource_ShouldBeAWilcoAccountOfThePbsRealm()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsIdentityRules.UserId(ProxmoxPersonKind.Entra, "Alice@example.net"), Is.EqualTo(Alice));
            Assert.That(PbsIdentityRules.UserId(ProxmoxPersonKind.Local, "bob"), Is.EqualTo("wilco~local~bob@pbs"));
            Assert.That(PbsIdentityRules.UserId(ProxmoxPersonKind.Assumed, "wilco-systeme"), Is.EqualTo("wilco-systeme@pbs"));
            Assert.That(PbsIdentityRules.UserId(ProxmoxPersonKind.Entra, new string('a', 60) + "@x.example.com"), Is.Null, "64 caractères au plus chez PBS");
            Assert.That(PbsIdentityRules.ToWilco(Alice), Is.EqualTo("alice@example.net@wilco"));
            Assert.That(PbsIdentityRules.IsManaged("root@pam"), Is.False);
            Assert.That(PbsIdentityRules.IsManaged("wilco-provision@pbs"), Is.False);
            Assert.That(PbsIdentityRules.IsManagedAuthId(Alice + "!auto"), Is.True);
            Assert.That(PbsIdentityRules.IsManagedAuthId(Alice + "!other"), Is.False);
        });
    }

    [Test]
    public void Parse_WhenTheWishCarriesRights_ShouldRoundTripAndRefuseAnythingElse()
    {
        IReadOnlyList<PbsAclEntry> entries = [new("/datastore/b/paris", "DatastoreAdmin", true), new("/datastore/b", "DatastoreAdmin", false)];

        Assert.Multiple(() =>
        {
            Assert.That(PbsIdentityRules.Parse(PbsIdentityRules.Format(entries)), Is.EqualTo(entries));
            Assert.That(PbsIdentityRules.Format([]), Is.Null);
            Assert.That(PbsIdentityRules.Parse(null), Is.Empty);
            Assert.That(PbsIdentityRules.Parse("OperateurInfra"), Is.Null);
            Assert.That(PbsIdentityRules.Parse("pbs:Admin /datastore/b 1"), Is.Null, "Admin seulement sur /");
            Assert.That(PbsIdentityRules.Parse("pbs:DatastoreAdmin / 1"), Is.Null);
            Assert.That(PbsIdentityRules.Parse("pbs:NoAccess / 1"), Is.Null);
            Assert.That(PbsIdentityRules.Parse("pbs:DatastoreAdmin /datastore/../access 1"), Is.Null);
        });
    }

    [Test]
    public void Build_WhenPeopleHaveRights_ShouldWishTheirPbsRightsAndTheTechnicalAccount()
    {
        var people = new[]
        {
            new ProxmoxPerson(ProxmoxPersonKind.Entra, "oid-a", "alice@example.net", true, ["g1"], "oid-a"),
            new ProxmoxPerson(ProxmoxPersonKind.Entra, "oid-b", "bob@example.net", true, [], "oid-b")
        };
        var assignments = new[] { new AssignmentDto { PrincipalType = PrincipalType.Group, PrincipalId = "g1", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All } };

        var wishes = PbsWishBuilder.Build(people, assignments, AccessRules.Grants, Server, _Links);

        Assert.Multiple(() =>
        {
            Assert.That(wishes.Single(w => w.ExternalId == "oid-a").Profile, Is.EqualTo("pbs:Admin / 1"));
            Assert.That(wishes.Single(w => w.ExternalId == "oid-b").Profile, Is.Null, "sans droit d'écriture : pas de compte");
            Assert.That(wishes.Single(w => w.Kind == ProxmoxPersonKind.Assumed).Login, Is.EqualTo("wilco-systeme"));
        });
    }

    // ------------------------------------------------------------------ ACL plan, paths of the creation token

    [Test]
    public void PlanAcl_WhenAKeptAccountHasExtraOrMissingRights_ShouldFixTheAccountAndEachOfItsTokens()
    {
        var wanted = new Dictionary<string, IReadOnlyList<PbsAclEntry>> { [Alice] = [new("/datastore/b/paris", "DatastoreAdmin", true)] };
        var tokens = new Dictionary<string, IReadOnlyList<string>> { [Alice] = ["wilco", "auto"] };
        PbsActualAcl[] actual =
        [
            new("/datastore/b/paris", Alice, "DatastoreAdmin", true), new("/", Alice + "!wilco", "Admin", true), new("/", "root@pam", "Admin", true),
            new("/", "wilco~bob@pbs", "Admin", true)
        ];

        var plan = PbsIdentityRules.PlanAcl(wanted, tokens, actual).Select(a => $"{a.Kind} {a.AuthId} {a.Role} {a.Path}").ToList();

        Assert.That(plan, Is.EqualTo(new[]
        {
            $"Remove {Alice}!wilco Admin /", $"Set {Alice}!wilco DatastoreAdmin /datastore/b/paris", $"Set {Alice}!auto DatastoreAdmin /datastore/b/paris"
        }));
    }

    [TestCase("GET", "access/users?include_tokens=1", "", ExpectedResult = true)]
    [TestCase("GET", "access/acl", "", ExpectedResult = true)]
    [TestCase("POST", "access/users", "userid=wilco~alice@x.example.com@pbs;comment=oid", ExpectedResult = true)]
    [TestCase("POST", "access/users", "userid=wilco~alice@x.example.com@pbs;password=x", ExpectedResult = false)]
    [TestCase("POST", "access/users", "userid=eve@pbs", ExpectedResult = false)]
    [TestCase("DELETE", "access/users/root%40pam", "", ExpectedResult = false)]
    [TestCase("DELETE", "access/users/wilco-provision%40pbs", "", ExpectedResult = false)]
    [TestCase("DELETE", "access/users/wilco~alice%40x.example.com%40pbs", "", ExpectedResult = true)]
    [TestCase("POST", "access/users/wilco~alice%40x.example.com%40pbs/token/wilco", "expire=1", ExpectedResult = true)]
    [TestCase("POST", "access/users/wilco~alice%40x.example.com%40pbs/token/root", "expire=1", ExpectedResult = false)]
    [TestCase("PUT", "access/acl", "path=/datastore/b/paris;role=DatastoreAdmin;auth-id=wilco~alice@x.example.com@pbs!wilco;propagate=1", ExpectedResult = true)]
    [TestCase("PUT", "access/acl", "path=/;role=Admin;auth-id=wilco-systeme@pbs;propagate=1", ExpectedResult = true)]
    [TestCase("PUT", "access/acl", "path=/;role=Admin;auth-id=wilco-provision@pbs!provision", ExpectedResult = false)]
    [TestCase("PUT", "access/acl", "path=/;role=Admin;auth-id=root@pam", ExpectedResult = false)]
    [TestCase("PUT", "access/acl", "path=/datastore/b;role=Admin;auth-id=wilco-systeme@pbs", ExpectedResult = false)]
    [TestCase("PUT", "access/acl", "path=/;role=Admin;group=admins", ExpectedResult = false)]
    [TestCase("POST", "admin/datastore/b/gc", "", ExpectedResult = false)]
    [TestCase("GET", "access/users?include_tokens=1&x=1", "", ExpectedResult = false)]
    public bool Autorise_WhenTheCreationTokenAsks_ShouldOnlyTouchWilcoAccountsAndAllowedRoles(string method, string path, string form) =>
        PbsProvisionnementPaths.Autorise(new HttpMethod(method), path,
            form.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Split('=', 2)).Select(p => new KeyValuePair<string, string?>(p[0], p[1])));

    // ------------------------------------------------------------------ choice of token

    private static Emetteur Person(string oid = "oid-alice", NatureEmetteur nature = NatureEmetteur.Personne) => new(oid, "alice@example.net", nature, null, null);

    private static ChoixJeton Choose(bool active, Emetteur emetteur, Dictionary<string, string>? links = null, params string[] secrets) =>
        JetonEcriturePbs.Choisir(active, emetteur, p => links?.GetValueOrDefault(p), (user, token) => secrets.Contains($"{user}!{token}"));

    [Test]
    public void Choisir_WhenEachCaseArrives_ShouldPickThePersonTheTechnicalAccountOrRefuse()
    {
        var links = new Dictionary<string, string> { ["oid-alice"] = Alice };

        Assert.Multiple(() =>
        {
            Assert.That(Choose(false, Person()).Source, Is.EqualTo(SourceJeton.Datacenter), "identités PBS éteintes : jeton du serveur");
            Assert.That(Choose(true, Person(), links, Alice + "!wilco").TokenId, Is.EqualTo(Alice + "!wilco"));
            Assert.That(Choose(true, Person(nature: NatureEmetteur.Auto), links, Alice + "!auto").TokenId, Is.EqualTo(Alice + "!auto"));
            Assert.That(Choose(true, Person("oid-bob"), links, Alice + "!wilco").Source, Is.EqualTo(SourceJeton.Refus), "absent : refus, jamais de repli");
            Assert.That(Choose(true, Person(), links).Source, Is.EqualTo(SourceJeton.Refus), "secret absent : refus");
            Assert.That(Choose(true, new Emetteur("system:labo", null, NatureEmetteur.Systeme, null, null), null, "wilco-systeme@pbs!wilco").TokenId,
                Is.EqualTo("wilco-systeme@pbs!wilco"));
            Assert.That(Choose(true, Person(), new Dictionary<string, string> { ["oid-alice"] = "root@pam" }, "root@pam!wilco").Source, Is.EqualTo(SourceJeton.Refus),
                "un lien vers un compte qui n'est pas à wilco ne sert jamais");
        });
    }

    // The connector: the person's PBS header, refusal without identity, the server's token when identities are off.
    [TestCase(true, true, "PBSAPIToken=" + Alice + "!wilco:secret-wilco", StatutResultat.Ok)]
    [TestCase(true, false, null, StatutResultat.Refuse)]
    [TestCase(false, false, "PBSAPIToken=wilco@pbs!app:secret", StatutResultat.Ok)]
    public async Task ExecuterAsync_WhenAPbsWriteIsSigned_ShouldUseThePersonsPbsTokenOrRefuse(bool active, bool ready, string? header, StatutResultat statut)
    {
        using var zone = new Zone();
        if (active)
            zone.Activate();
        if (ready)
            zone.Ready("oid-alice", Alice);

        var result = await zone.ExecuteAsync(Person());

        Assert.Multiple(() =>
        {
            Assert.That(result.Statut, Is.EqualTo(statut));
            Assert.That(zone.Headers, header is null ? Is.Empty : Is.EqualTo(new[] { header }));
            if (statut == StatutResultat.Refuse)
                Assert.That(result.Code, Is.EqualTo(CodesVeto.IdentiteAbsente));
        });
    }

    // ------------------------------------------------------------------ pass against the fake PBS

    [Test]
    public async Task RunAsync_WhenRunAgainstTheFakePbs_ShouldCreateAccountsTokensAndAclThenRemoveALeaver()
    {
        var options = new FakePveOptions { Mode = "pbs" };
        await using var pbs = FakePveApp.Build(options, configure: builder => builder.WebHost.UseTestServer());
        await pbs.StartAsync();
        using var http = pbs.GetTestClient();
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PBSAPIToken={FakePbsState.ProvisioningTokenId}:{options.TokenSecret}");
        var state = (FakePbsState)pbs.Services.GetService(typeof(FakePbsState))!;
        var coffre = new MemoryCoffre();
        var access = new PbsIdentityAccess(new TransportProvisionnementPbs(new TestServerTransport(http)), TimeSpan.FromSeconds(10));
        var provisioner = new PbsIdentityProvisioner(coffre, new NoAudit(), TimeProvider.System, NullLogger.Instance);
        var alice = new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "oid-a", "alice@example.net", "pbs:DatastoreAdmin /datastore/backups/paris 1", true, "oid-a");

        var first = await provisioner.RunAsync(Server, access, [alice, PbsWishBuilder.SystemWish()], 90, CancellationToken.None);
        var second = await provisioner.RunAsync(Server, access, [alice, PbsWishBuilder.SystemWish()], 90, CancellationToken.None);
        var aclAfterSecond = state.AclEntries.ToList();
        var leave = await provisioner.RunAsync(Server, access, [alice with { Profile = null }, PbsWishBuilder.SystemWish()], 90, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first is { Created: 5, Failed: 0, Refused: 0 }, Is.True, $"{first}");
            Assert.That(second is { Created: 0, Deleted: 0, Updated: 0, Failed: 0 }, Is.True, $"{second}");
            Assert.That(aclAfterSecond, Is.EquivalentTo(new[]
            {
                $"/datastore/backups/paris|DatastoreAdmin|{Alice}|1", $"/datastore/backups/paris|DatastoreAdmin|{Alice}!wilco|1",
                $"/datastore/backups/paris|DatastoreAdmin|{Alice}!auto|1", "/|Admin|wilco-systeme@pbs|1", "/|Admin|wilco-systeme@pbs!wilco|1"
            }));
            Assert.That(leave is { Deleted: 3, Failed: 0 }, Is.True, $"{leave}");
            Assert.That(state.CreatedUsers.Keys, Is.EquivalentTo(new[] { "wilco-systeme@pbs" }));
            Assert.That(state.AclEntries.Any(a => a.Contains(Alice, StringComparison.Ordinal)), Is.False);
            Assert.That(coffre.Lire(CleSecret.DeLaPersonne(Server, Alice, "wilco")), Is.Null);
            Assert.That(coffre.Lire(CleSecret.DeLaPersonne(Server, "wilco-systeme@pbs", "wilco")), Is.Not.Null);
            Assert.That(coffre.Lire(CleSecret.DuLien(Server, "oid-a")), Is.Null);
        });
    }

    [Test]
    public async Task RunAsync_WhenAPersonIsReady_ShouldLinkHerAndCommentTheAccountWithHerId()
    {
        var options = new FakePveOptions { Mode = "pbs" };
        await using var pbs = FakePveApp.Build(options, configure: builder => builder.WebHost.UseTestServer());
        await pbs.StartAsync();
        using var http = pbs.GetTestClient();
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PBSAPIToken={FakePbsState.ProvisioningTokenId}:{options.TokenSecret}");
        var state = (FakePbsState)pbs.Services.GetService(typeof(FakePbsState))!;
        var coffre = new MemoryCoffre();
        var access = new PbsIdentityAccess(new TransportProvisionnementPbs(new TestServerTransport(http)), TimeSpan.FromSeconds(10));
        var alice = new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "oid-a", "alice@example.net", "pbs:Admin / 1", true, "oid-a");
        coffre.Ecrire(CleSecret.DuProvisionnement(Server), "provision");

        var report = await new PbsIdentityProvisioner(coffre, new NoAudit(), TimeProvider.System, NullLogger.Instance).RunAsync(Server, access, [alice], 90,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(state.CreatedUsers[Alice], Is.EqualTo("oid-a"));
            Assert.That(coffre.Lire(CleSecret.DuLien(Server, "oid-a")), Is.EqualTo(Alice));
            Assert.That(report.Accounts!.Single().Group, Is.EqualTo("Admin /"));
            Assert.That(JetonEcriturePbs.Resoudre(coffre, Server, Person("oid-a")).Choix.TokenId, Is.EqualTo(Alice + "!wilco"),
                "l'écriture suivante part avec le jeton créé");
        });
    }

    /// <summary>The rights are read again once the accounts are removed: this reading failing, who left and what was removed are still told.</summary>
    [Test]
    public async Task RunAsync_WhenTheRightsCannotBeReadAfterTheRemovals_ShouldStillTellWhoLeft()
    {
        ProxmoxActualUser Account(ProxmoxIdentityWish wish) => new(PbsIdentityRules.UserId(wish.Kind, wish.Login)!, wish.ExternalId, true, [], []);
        var stays = new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "oid-a", "alice@example.net", "pbs:Admin / 1", true, "oid-a");
        var leaves = new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "oid-b", "bob@example.net", null, true, "oid-b");
        var access = new UnreadableRights([Account(stays), Account(leaves)]);
        var told = new CollecteProvisionnement();

        var report = await new PbsIdentityProvisioner(new MemoryCoffre(), told, TimeProvider.System, NullLogger.Instance, told).RunAsync(Server, access, [stays, leaves], 90,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(report.Failed, Is.EqualTo(1));
            Assert.That(told.Departs, Is.EqualTo(new[] { "oid-b" }));
            Assert.That(told.Audit.Any(a => a is { Kind: ProxmoxIdentityActionKind.DeleteUser, Success: true }), Is.True);
            Assert.That(told.Audit.Any(a => !a.Success), Is.True, "the failure itself");
        });
    }

    /// <summary>PBS server that does everything, except say its rights.</summary>
    private sealed class UnreadableRights(IReadOnlyList<ProxmoxActualUser> users) : IPbsIdentityAccess
    {
        public Task<IReadOnlyList<ProxmoxActualUser>> ListUsersAsync(CancellationToken ct) => Task.FromResult(users);

        public Task<IReadOnlyList<PbsActualAcl>> ListAclAsync(CancellationToken ct) =>
            Task.FromException<IReadOnlyList<PbsActualAcl>>(new HttpRequestException("read timeout"));

        public Task CreateUserAsync(string userId, string comment, CancellationToken ct) => Task.CompletedTask;

        public Task<string> CreateTokenAsync(string userId, string tokenName, long expire, CancellationToken ct) => Task.FromResult("secret");

        public Task DeleteTokenAsync(string userId, string tokenName, CancellationToken ct) => Task.CompletedTask;

        public Task DeleteUserAsync(string userId, CancellationToken ct) => Task.CompletedTask;

        public Task EnableUserAsync(string userId, CancellationToken ct) => Task.CompletedTask;

        public Task SetAclAsync(string authId, string path, string role, bool propagate, bool remove, CancellationToken ct) => Task.CompletedTask;
    }

    [Test]
    public async Task Plan_WhenLoginTooLong_ShouldRefuseAsUnusable()
    {
        var options = new FakePveOptions { Mode = "pbs" };
        await using var pbs = FakePveApp.Build(options, configure: builder => builder.WebHost.UseTestServer());
        await pbs.StartAsync();
        using var http = pbs.GetTestClient();
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PBSAPIToken={FakePbsState.ProvisioningTokenId}:{options.TokenSecret}");
        var state = (FakePbsState)pbs.Services.GetService(typeof(FakePbsState))!;
        var access = new PbsIdentityAccess(new TransportProvisionnementPbs(new TestServerTransport(http)), TimeSpan.FromSeconds(10));
        // Valid Proxmox name, but "wilco~…@pbs" exceeds PBS's 64 characters.
        var longue = new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "oid-l", new string('a', 55) + "@example.net", "pbs:Admin / 1", true, "oid-l");

        var report = await new PbsIdentityProvisioner(new MemoryCoffre(), new NoAudit(), TimeProvider.System, NullLogger.Instance).RunAsync(Server, access, [longue], 90,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(report is { Refused: 1, Created: 0, Failed: 0 }, Is.True, $"{report}");
            Assert.That(state.CreatedUsers, Is.Empty, "aucun compte au nom trop long");
        });
    }

    // ------------------------------------------------------------------ outils

    /// <summary>Local connector of a test PBS server (armed by default), in-memory vault, sent headers kept.</summary>
    private sealed class Zone : IDisposable
    {
        private readonly ECDsa _Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly TrousseauCles _Keyring = new();
        private readonly MemoryCoffre _Coffre = new();
        private readonly ArmementCoeur _Armement;

        public Zone()
        {
            _Keyring.Ajouter("k", _Key.ExportSubjectPublicKeyInfo());
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
            settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
            Server = TestData.Datacenter(PbsIdentityTests.Server, DatacenterProtection.Test) with { Kind = EndpointKind.Pbs, TokenId = "wilco@pbs!app" };
            var servers = Substitute.For<IPbsServerRepository>();
            servers.GetAsync(PbsIdentityTests.Server, Arg.Any<CancellationToken>()).Returns(Server);
            Handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Recorder(Headers));
            _Armement = new ArmementCoeur(new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(), Substitute.For<IDatacenterRepository>(),
                servers, null);
            Connector = new ConnecteurLocal("local", _Keyring, Handlers, _Armement, settings, TimeProvider.System, NullLogger.Instance, null, null, _Coffre);
            Connector.Ouvrir(ProxmoxConnection.From(Server));
        }

        public IProxmoxHttpHandlerFactory Handlers { get; } = Substitute.For<IProxmoxHttpHandlerFactory>();
        public List<string> Headers { get; } = [];
        public ConnecteurLocal Connector { get; }
        public DatacenterRecord Server { get; }

        public void Activate() => _Coffre.Ecrire(CleSecret.DuProvisionnement(PbsIdentityTests.Server), "provision");

        public void Ready(string principal, string user)
        {
            _Coffre.Ecrire(CleSecret.DuLien(PbsIdentityTests.Server, principal), user);
            _Coffre.Ecrire(CleSecret.DeLaPersonne(PbsIdentityTests.Server, user, "wilco"), "secret-wilco");
        }

        public async Task<Resultat> ExecuteAsync(Emetteur emetteur)
        {
            var user = new AppUser(emetteur.Oid!, emetteur.Upn ?? "", [], null, null);
            using var scope = _Armement.Ouvrir(user, Server);
            var now = TimeProvider.System.GetUtcNow();
            var order = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", PbsIdentityTests.Server, emetteur, scope.Id,
                new Ecriture(CibleEcriture.Pbs, "POST", "admin/datastore/backups/gc", [], 20));
            return await Connector.ExecuterAsync(new SignataireOrdres("k", _Key).Signer(order), null, CancellationToken.None);
        }

        public void Dispose()
        {
            Connector.Dispose();
            _Keyring.Dispose();
            _Key.Dispose();
        }
    }

    private sealed class Recorder(List<string> headers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (headers)
                headers.Add(request.Headers.GetValues("Authorization").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":\"UPID:pbs:00000001:00000001:00000001:garbage_collection:backups:x:\"}"), RequestMessage = request
            });
        }
    }

    private sealed class MemoryCoffre : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Values = new(StringComparer.Ordinal);
        public string? Lire(CleSecret cle) => _Values.GetValueOrDefault(cle.Texte);
        public void Ecrire(CleSecret cle, string valeur) => _Values[cle.Texte] = valeur;
        public bool Effacer(CleSecret cle) => _Values.Remove(cle.Texte);
    }

    private sealed class NoAudit : IIdentityAudit
    {
        public Task RecordAsync(IdentityAuditEntry entry, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>Transport to the in-memory fake PBS; an error response throws with its code.</summary>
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
