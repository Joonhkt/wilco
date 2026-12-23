using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     "wilco creates the token" ("New datacenter" wizard): the root session allow list, the plan derived from the commands,
///     then the whole flow against the fake Proxmox (ticket, second factor, token already present) with a canary password that must
///     not come out anywhere (log, audit, result, error).
/// </summary>
[TestFixture]
public sealed class JetonInitialTests
{
    private const string Sentinel = "S3ntinel-Pa55-0f-r00t";
    private static readonly JetonInitialCible _Cible = new("robot@pve", "wilco", null);

    [Test]
    public void Autorise_WhenRequestIsOutsideTheCommands_ShouldRefuse()
    {
        static KeyValuePair<string, string?>[] F(params (string K, string V)[] f) => f.Select(x => new KeyValuePair<string, string?>(x.K, x.V)).ToArray();
        Assert.Multiple(() =>
        {
            // Allowed: exactly the actions of the commands, for this user and this token.
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/ticket", F(("username", "root@pam"), ("password", "x"))), Is.True);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Get, "access/users?full=1"), Is.True);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/users", F(("userid", "robot@pve"), ("comment", "wilco"))), Is.True);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/roles", F(("roleid", "Wilco"), ("privs", TokenCommands.PveRolePrivilegesFor(8)))), Is.True);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "Wilco"), ("propagate", "1"))), Is.True);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/users/robot%40pve/token/wilco", F(("privsep", "0"))), Is.True);
            // Refused: other user, modified role (even in append), other role, other path, privilege-separated token, deletion, group.
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/users", F(("userid", "eve@pam"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Put, "access/roles/Wilco", F(("privs", "VM.Audit"), ("append", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/roles", F(("roleid", "Wilco"), ("privs", "VM.Audit"))), Is.False, "moins que les commandes");
            // Free name suggested ("Wilco-2"): only the target's, never just any role.
            var autre = _Cible with { Role = "Wilco-2" };
            Assert.That(JetonInitialPaths.Autorise(autre, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "Wilco-2"), ("propagate", "1"))), Is.True);
            Assert.That(JetonInitialPaths.Autorise(autre, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "Wilco"), ("propagate", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible with { Role = "Ops" }, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "Ops"), ("propagate", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/roles", F(("roleid", "Administrator"), ("privs", "Sys.Modify"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "Administrator"), ("propagate", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Put, "access/acl", F(("path", "/pool/labo"), ("users", "robot@pve"), ("roles", "WilcoLabo"), ("propagate", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/users/robot%40pve/token/wilco", F(("privsep", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/users/robot%40pve/token/autre", F(("privsep", "0"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Delete, "access/users/robot%40pve/token/wilco"), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/users", F(("userid", "robot@pve"), ("groups", "admins"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Get, "nodes"), Is.False);
            // The ACL is read (rights the user already holds carried over), never filtered nor erased.
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Get, "access/acl"), Is.True);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Get, "access/acl?path=/"), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Delete, "access/acl"), Is.False);
            // Bounded to the chosen access and to the privileges of the commands (exact list of the commands).
            var lecture = _Cible with { Access = PveTokenAccess.ReadOnly };
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Post, "access/roles", F(("roleid", "Wilco"), ("privs", "VM.Audit,Permissions.Modify"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Put, "access/roles/Wilco", F(("privs", "Realm.Allocate"), ("append", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(_Cible, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "PVEAuditor"), ("propagate", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(lecture, HttpMethod.Post, "access/roles", F(("roleid", "Wilco"), ("privs", TokenCommands.PveRolePrivilegesFor(9)))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(lecture, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "Wilco"), ("propagate", "1"))), Is.False);
            Assert.That(JetonInitialPaths.Autorise(lecture, HttpMethod.Put, "access/acl", F(("path", "/"), ("users", "robot@pve"), ("roles", "PVEAuditor"), ("propagate", "1"))), Is.True);
        });
    }

    [Test]
    public void PvePlan_WhenAccessIsChosen_ShouldPutWhatTheCommandsPut()
    {
        foreach (var access in Enum.GetValues<PveTokenAccess>())
        {
            var script = TokenCommands.PveScript("robot", "wilco", access);
            var plan = TokenCommands.PvePlan("robot", "wilco", access, 9);
            Assert.That(plan.UserId, Is.EqualTo("robot@pve"), access.ToString());
            foreach (var grant in plan.Grants)
            {
                Assert.That(script, Does.Contain($"pveum aclmod {(grant.Path == "/" ? "/" : $"'{grant.Path}'")} -user 'robot@pve' -role {grant.Role}"), $"{access} {grant.Role}");
                if (grant.Privileges is { } privileges)
                    Assert.That(script.Replace("$GA", TokenCommands.Pve9GuestAgentPrivilege, StringComparison.Ordinal), Does.Contain($"--privs \"{privileges}\""), $"{access} {grant.Role}");
            }
        }

        Assert.That(TokenCommands.PvePlan("robot", "wilco", PveTokenAccess.Manage, 8).Grants[0].Privileges, Does.Contain(TokenCommands.Pve8GuestAgentPrivilege));
    }

    [Test]
    public void RefusedCertificate_WhenThePolicyDoesNotAcceptThePresentedCertificate_ShouldStopBeforeThePassword()
    {
        static ProxmoxConnection C(string? pin = null, string? ca = null) => new()
        {
            DatacenterId = "t", DatacenterName = "t", ApiUrl = "https://pve:8006", TokenId = "", TokenSecret = "", TlsFingerprint = pin, TlsCaCertificate = ca
        };
        Assert.Multiple(() =>
        {
            Assert.That(TokenBootstrapRules.RefusedCertificate(true, "AA:BB", false, C()), Is.True, "auto-signé en vérification standard");
            Assert.That(TokenBootstrapRules.RefusedCertificate(true, "AA:BB", true, C()), Is.False, "certificat reconnu");
            Assert.That(TokenBootstrapRules.RefusedCertificate(true, "AA:BB", false, C("AA:BB")), Is.False, "empreinte acceptée");
            Assert.That(TokenBootstrapRules.RefusedCertificate(true, "AA:BB", false, C("CC:DD")), Is.True, "autre empreinte");
            Assert.That(TokenBootstrapRules.RefusedCertificate(true, null, false, C()), Is.False, "nœud injoignable : pas un certificat");
            // Successful handshake (CA accepted), then cut: the password may have been sent, this is not "certificate to check".
            Assert.That(TokenBootstrapRules.RefusedCertificate(false, "AA:BB", false, C(ca: "-----BEGIN CERTIFICATE-----")), Is.False, "CA acceptée, coupure ensuite");
        });
    }

    private FakePveOptions _Options = null!;
    private WebApplication _Pve = null!;
    private FakePveState _State = null!;
    private HttpClient _Http = null!;
    private readonly List<string> _Logs = [];
    private IAuditService _Audit = null!;
    private IProxmoxClientFactory _Clients = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Options = new FakePveOptions { RootPassword = Sentinel };
        await StartAsync();
    }

    private async Task StartAsync()
    {
        _Pve = FakePveApp.Build(_Options, configure: builder => builder.WebHost.UseTestServer());
        await _Pve.StartAsync();
        _State = _Pve.Services.GetService(typeof(FakePveState)) as FakePveState ?? throw new InvalidOperationException();
        _Http = _Pve.GetTestClient();
        _Logs.Clear();
        _Audit = Substitute.For<IAuditService>();
        _Clients = Substitute.For<IProxmoxClientFactory>();
        var logger = new ListLogger(_Logs);
        _Clients.CreateForTokenBootstrap(Arg.Any<ProxmoxConnection>(), Arg.Any<JetonInitialCible>(), Arg.Any<CertificateCapture?>()).Returns(call =>
        {
            var connection = call.Arg<ProxmoxConnection>();
            var entries = new EntryFailover([connection.ApiUrl], TimeProvider.System);
            // In-memory server (TestServer): no network to wait for. The 10 s per-request timeout only measured the machine's load
            // (failure at 11 s during 5 builds, green alone in 5 s); no test of the class is about a timeout.
            return new ProxmoxClient(connection, ConnecteurLocal.TransportJetonInitial(connection, _Http, entries, call.Arg<JetonInitialCible>(), logger), entries, logger,
                TimeSpan.FromMinutes(2));
        });
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Http.Dispose();
        await _Pve.DisposeAsync();
    }

    private static TokenBootstrapRequest Request(string tokenId = "robot@pve!wilco", string password = Sentinel, string? otp = null, bool verifyTls = true) => new()
    {
        Settings = new DatacenterUpsertRequest { Name = "Paris DC2", ApiUrl = "http://localhost", TokenId = tokenId, VerifyTls = verifyTls },
        Password = password, Otp = otp
    };

    private Task<TokenBootstrapResult> RunAsync(TokenBootstrapRequest request) =>
        new DatacenterTokenBootstrapService(_Clients, _Audit, new EndpointUrlRules(true)).CreateAsync(request, new AppUser("user:jules", "jules@example.com", [], null, null), CancellationToken.None);

    private string AuditText() => string.Join("\n", _Audit.ReceivedCalls().SelectMany(c => c.GetArguments()).Select(a => a?.ToString() + " "
        + (a is AuditContext c ? $"{c.Details} {c.CurrentDetail?.ToString()}" : "")));

    [Test]
    public async Task CreateAsync_WhenRootLogsIn_ShouldCreateWhatTheCommandsCreateAndNeverLeakThePassword()
    {
        var result = await RunAsync(Request());

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(TokenBootstrapStatus.Created));
            Assert.That(result.TokenSecret, Is.Not.Empty);
            Assert.That(_State.RootRole(TokenCommands.PveRole), Is.EqualTo(TokenCommands.PveRolePrivilegesFor(9)));
            Assert.That(_State.RootAcl(), Is.EquivalentTo(new[] { ("/", "robot@pve", TokenCommands.PveRole) }));
            Assert.That(_Audit.ReceivedCalls().Select(c => c.GetArguments()[1]), Does.Contain(AuditActions.DatacenterTokenBootstrap));
            Assert.That(string.Join("\n", _Logs) + result + AuditText(), Does.Not.Contain(Sentinel).And.Not.Contain(result.TokenSecret!));
        });
    }

    [Test]
    public async Task CreateAsync_WhenPasswordIsWrong_ShouldAuditTheFailureWithoutThePassword()
    {
        ApiException? ex = null;
        try
        {
            await RunAsync(Request(password: Sentinel + "-faux"));
        }
        catch (ApiException e)
        {
            ex = e;
        }

        Assert.That(ex, Is.Not.Null);

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message + ex.TechnicalDetails + ex, Does.Not.Contain(Sentinel));
            Assert.That(_Audit.ReceivedCalls().Select(c => c.GetArguments()[4]).OfType<AuditContext>().Single().Success, Is.False);
            Assert.That(string.Join("\n", _Logs) + AuditText(), Does.Not.Contain(Sentinel));
            Assert.That(_State.RootAcl(), Is.Empty);
        });
    }

    [Test]
    public void CreateAsync_WhenCertificateIsNotVerified_ShouldSendNothing()
    {
        Assert.That(async () => await RunAsync(Request(verifyTls: false)), Throws.InstanceOf<ApiException>());

        _Clients.DidNotReceiveWithAnyArgs().CreateForTokenBootstrap(default!, default!, default);
        Assert.That(() => ConnecteurLocal.TransportJetonInitial(new ProxmoxConnection
        {
            DatacenterId = "t", DatacenterName = "t", ApiUrl = "https://pve", TokenId = "", TokenSecret = "", VerifyTls = false
        }, _Http, new EntryFailover(["https://pve"], TimeProvider.System), _Cible, new ListLogger(_Logs)), Throws.InvalidOperationException);
    }

    [TestCase("root@pam!wilco", "admin@pve")]
    [TestCase("admin@pve!wilco", "admin@pve")]
    public void CreateAsync_WhenTokenUserIsRootOrTheLoginAccount_ShouldRefuseBeforeAnyCall(string tokenId, string account)
    {
        // privsep=0: a token of root (or of the account signing in) would have all its rights, whatever access is chosen.
        Assert.That(async () => await RunAsync(Request(tokenId) with { Account = account, Access = PveTokenAccess.ReadOnly }), Throws.InstanceOf<ApiException>());
        _Clients.DidNotReceiveWithAnyArgs().CreateForTokenBootstrap(default!, default!, default);
    }

    [Test]
    public void Wizard_WhenSwitchingToManualCommands_ShouldForgetTheRootPassword()
    {
        var dialog = Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Infrastructure", "DatacenterFormDialog");
        var markup = ReadSource(dialog + ".razor");
        var code = ReadSource(dialog + ".Jeton.razor.cs").ReplaceLineEndings("\n");

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Not.Contain("() => _TokenManual = true"), "« Le faire moi-même » passe par UseManualToken");
            Assert.That(markup, Does.Contain("@onclick=\"UseManualToken\""));
            Assert.That(code, Does.Contain("private void UseManualToken()\n    {\n        if (_Bootstrap is { Status: TokenBootstrapStatus.Created })\n            return;\n        _TokenManual = true;\n        ForgetRootSecrets();"));
        });
    }

    [Test]
    public void Wizard_WhenTheTokenIsCreated_ShouldNotOfferTheManualScreenThatShowsItsSecret()
    {
        // The manual screen binds the secret to the "Token secret" field (DOM, eye); the created secret stays in the circuit.
        var dialog = Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Infrastructure", "DatacenterFormDialog");
        var markup = ReadSource(dialog + ".razor").ReplaceLineEndings("\n");
        var code = ReadSource(dialog + ".Jeton.razor.cs").ReplaceLineEndings("\n");
        var button = markup.IndexOf("@onclick=\"UseManualToken\"", StringComparison.Ordinal);
        var guard = markup.LastIndexOf("@if (_Bootstrap is not { Status: TokenBootstrapStatus.Created })", button, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(guard, Is.GreaterThan(0).And.GreaterThan(button - 200), "lien « Le faire moi-même » caché une fois le jeton créé");
            Assert.That(code, Does.Contain("private void UseManualToken()\n    {\n        if (_Bootstrap is { Status: TokenBootstrapStatus.Created })\n            return;"));
        });
    }

    [Test]
    public async Task CreateAsync_WhenTokenExists_ShouldWriteNothingAndProposeAFreeName()
    {
        // The fake creates by default the user of the configured token, with that token.
        var result = await RunAsync(Request(_Options.TokenId));

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(TokenBootstrapStatus.TokenExists));
            Assert.That(result.SuggestedTokenId, Is.EqualTo(_Options.TokenId + "-2"));
            Assert.That(result.TokenSecret, Is.Null);
            Assert.That(_State.RootAcl(), Is.Empty);
            Assert.That(_State.RootRole(TokenCommands.PveRole), Is.Null);
            Assert.That(_Audit.ReceivedCalls().Select(c => c.GetArguments()[4]).OfType<AuditContext>().Single().Success, Is.False);
        });
    }

    [Test]
    public async Task CreateAsync_WhenTheUserExistsWithoutTheAppMarker_ShouldWriteNothingAndProposeAnotherUser()
    {
        // A user without wilco's mark is never taken over (privsep=0: their rights would go to the token).
        var refused = await RunAsync(Request("admin@pve!wilco"));
        var aclAfterRefusal = _State.RootAcl().Count;
        var created = await RunAsync(Request(refused.SuggestedTokenId!));
        // Created by wilco (its mark): reused for another token.
        var reused = await RunAsync(Request("admin-2@pve!autre"));

        Assert.Multiple(() =>
        {
            Assert.That(refused.Status, Is.EqualTo(TokenBootstrapStatus.UserNotFromApp));
            Assert.That(refused.SuggestedTokenId, Is.EqualTo("admin-2@pve!wilco"));
            Assert.That(refused.TokenSecret, Is.Null);
            Assert.That(aclAfterRefusal, Is.Zero);
            Assert.That(_Audit.ReceivedCalls().Select(c => c.GetArguments()[4]).OfType<AuditContext>().First().Success, Is.False);
            Assert.That(created.Status, Is.EqualTo(TokenBootstrapStatus.Created));
            Assert.That(reused.Status, Is.EqualTo(TokenBootstrapStatus.Created));
            Assert.That(reused.Steps[0], Does.Contain("admin-2@pve").And.Not.Contain("créé"));
        });
    }

    [TestCase(PveTokenAccess.Manage, PveTokenAccess.ReadOnly, "PVEAuditor")]
    [TestCase(PveTokenAccess.ReadOnly, PveTokenAccess.Manage, "Wilco")]
    public async Task CreateAsync_WhenTheAppUserAlreadyHoldsAnotherAccess_ShouldWriteNothingAndProposeAnotherUser(PveTokenAccess first, PveTokenAccess second,
        string neverAdded)
    {
        // Token with privsep=0 = all the rights of its user. A wilco user that already holds another access is neither
        // reused ("Read-only" would inherit management) nor widened (the old read token would become a management token).
        var created = await RunAsync(Request("robot@pve!wilco") with { Access = first });
        var before = _State.RootAcl();
        var result = await RunAsync(Request("robot@pve!wilco-2") with { Access = second });

        Assert.Multiple(() =>
        {
            Assert.That(created.Status, Is.EqualTo(TokenBootstrapStatus.Created));
            Assert.That(result.Status, Is.EqualTo(TokenBootstrapStatus.UserOtherAccess));
            Assert.That(result.TokenSecret, Is.Null);
            Assert.That(result.SuggestedTokenId, Is.EqualTo("robot-2@pve!wilco-2"));
            Assert.That(_State.RootAcl(), Is.EqualTo(before), "rien d'écrit");
            Assert.That(_State.RootAcl(), Does.Not.Contain(("/", "robot@pve", neverAdded)));
            Assert.That(_Audit.ReceivedCalls().Select(c => c.GetArguments()[4]).OfType<AuditContext>().Last().Success, Is.False);
        });
    }

    [Test]
    public void PveUserRules_WhenTheUserIsForeignOrTaken_ShouldOnlyKeepTheAppsAndProposeAFreeOne()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenCommands.PveUserCreatedByApp(TokenCommands.PveUserComment), Is.True);
            Assert.That(TokenCommands.PveUserCreatedByApp("wilco"), Is.True, "commentaire des anciennes commandes à la main");
            Assert.That(TokenCommands.PveUserCreatedByApp("wilco ops"), Is.False);
            // The manual commands set the same mark as "wilco creates the token".
            foreach (var access in Enum.GetValues<PveTokenAccess>())
                Assert.That(TokenCommands.PveScript("robot", "wilco", access), Does.Contain($"pveum user add 'robot@pve' --comment '{TokenCommands.PveUserComment}' || true"));
            Assert.That(TokenCommands.PveUserCreatedByApp(null), Is.False);
            Assert.That(TokenCommands.PveUserCreatedByApp("Admin " + TokenCommands.PveUserTag), Is.False);
            Assert.That(TokenCommands.FreePveUser("wilco@pve", ["wilco@pve", "wilco-2@pve", "wilco-3@pam"]), Is.EqualTo("wilco-3@pve"));
            Assert.That(TokenCommands.FreePveUser("wilco-2@pve", ["wilco@pve", "wilco-2@pve"]), Is.EqualTo("wilco-3@pve"));
        });
    }

    [TestCase(",Permissions.Modify", TestName = "CreateAsync_WhenTheWilcoRoleHasExtraPrivileges_ShouldWriteNothingAndProposeAFreeRole")]
    [TestCase("-Sys.Syslog", TestName = "CreateAsync_WhenTheWilcoRoleHasFewerPrivileges_ShouldWriteNothingAndProposeAFreeRole")]
    public async Task CreateAsync_WhenTheWilcoRoleHasOtherPrivileges_ShouldWriteNothingAndProposeAFreeRole(string change)
    {
        // A "Wilco" role with other privileges is never reused (more of them: they would go to the token) nor modified (fewer).
        var expected = TokenCommands.PveRolePrivilegesFor(9);
        var foreign = change[0] == '-' ? string.Join(',', expected.Split(',').Where(p => p != change[1..])) : expected + change;
        _State.SeedRootRole(TokenCommands.PveRole, foreign);
        var refused = await RunAsync(Request());
        var aclAfterRefusal = _State.RootAcl().Count;
        var created = await RunAsync(Request() with { Role = refused.SuggestedRole });

        Assert.Multiple(() =>
        {
            Assert.That(refused.Status, Is.EqualTo(TokenBootstrapStatus.RoleNotFromApp));
            Assert.That(refused.ConflictingRole, Is.EqualTo(TokenCommands.PveRole));
            Assert.That(refused.SuggestedRole, Is.EqualTo("Wilco-2"));
            Assert.That(aclAfterRefusal, Is.Zero);
            Assert.That(_Audit.ReceivedCalls().Select(c => c.GetArguments()[4]).OfType<AuditContext>().First().Success, Is.False);
            Assert.That(created.Status, Is.EqualTo(TokenBootstrapStatus.Created));
            Assert.That(_State.RootRole(TokenCommands.PveRole), Is.EqualTo(foreign), "rôle d'un autre jamais touché");
            Assert.That(_State.RootAcl(), Is.EquivalentTo(new[] { ("/", "robot@pve", "Wilco-2") }));
        });
    }

    [Test]
    public async Task CreateAsync_WhenTheWilcoRoleHasExactlyThePrivileges_ShouldReuseItAndRefuseAnyOtherRoleName()
    {
        _State.SeedRootRole(TokenCommands.PveRole, string.Join(',', TokenCommands.PveRolePrivilegesFor(9).Split(',').Reverse()));
        var reused = await RunAsync(Request());

        Assert.Multiple(() =>
        {
            Assert.That(reused.Status, Is.EqualTo(TokenBootstrapStatus.Created));
            Assert.That(string.Join("\n", reused.Steps), Does.Contain($"« {TokenCommands.PveRole} » repris"));
            Assert.That(async () => await RunAsync(Request("other@pve!wilco") with { Role = "Administrator" }), Throws.InstanceOf<ApiException>());
            Assert.That(TokenCommands.IsAppRole("Wilco-9", TokenCommands.PveRole) && !TokenCommands.IsAppRole("Wilco-10", TokenCommands.PveRole)
                        && !TokenCommands.IsAppRole("WilcoLabo", TokenCommands.PveRole) && TokenCommands.IsAppRole("WilcoLabo-2", TokenCommands.PveLaboRole), Is.True);
        });
    }

    [Test]
    public async Task CreateAsync_WhenRootHasASecondFactor_ShouldAskTheCodeThenCreate()
    {
        await TearDownAsync();
        _Options = new FakePveOptions { RootPassword = Sentinel, RootTotp = "482913" };
        await StartAsync();

        var asked = await RunAsync(Request());
        var created = await RunAsync(Request(otp: "482913"));

        Assert.Multiple(() =>
        {
            Assert.That(asked.Status, Is.EqualTo(TokenBootstrapStatus.NeedOtp));
            Assert.That(created.Status, Is.EqualTo(TokenBootstrapStatus.Created));
            Assert.That(string.Join("\n", _Logs) + AuditText(), Does.Not.Contain(Sentinel).And.Not.Contain("482913"));
        });
    }

    private sealed class ListLogger(List<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lines)
                lines.Add(formatter(state, exception) + " " + exception);
        }
    }
}
