using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Client management (beta) end to end, against the fake Metz cluster, the fake Semaphore (templates "Contrôler le tunnel VPN" and
///     "Lire les règles du pare-feu", ".reference" environment) and the fake Uptime Kuma (tags, certificates, badges): checks read in the background
///     (VPN, services, certificate and DNS, firewall, configuration, version, disks, network, maintenance window), home, "Check"
///     (arming, audit, task follow-up), refusals outside the scope. DNS is a stub (no real network call).
/// </summary>
[TestFixture]
public sealed class ClientChecksIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const string SemaphoreToken = "jeton-semaphore-controles";
    private const string ServicesUrl = "http://fake-services.test";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private DatacenterDto _Metz = null!;
    private HttpClient _Admin = null!;
    private HttpClient _Operator = null!;
    private HttpClient _SupportAcme = null!;
    private HttpClient _ConsultantVm = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(15) },
            configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();

        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        }) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakeMetzAsync();
        // DNS of the clients' domains: ACME points to its public IP, Citadelle elsewhere, the others do not resolve.
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IHostAddressResolver, FakeResolver>()));

        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Metz = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = ServicesUrl + "/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
        });
        await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{IntegrationType.UptimeKuma}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = ServicesUrl + "/kuma", Options = new IntegrationOptions { StatusPages = [FakeUptimeKumaState.Slug] }
        });
        await SendAsync<ClientImportResultDto>(_Admin, HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = _Metz.Id });

        _Operator = await PersonAsync("marc.metz", Profiles.OperateurClient, ScopeType.All, null);
        _SupportAcme = await PersonAsync("support.acme", Profiles.SupportClient, ScopeType.Client, "acme");
        _ConsultantVm = await PersonAsync("conso.vm", Profiles.SupportClient, ScopeType.Vm, $"{_Metz.Id}/5001");
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    // ------------------------------------------------------------------------------------------- Lecture

    [Test]
    public async Task Get_WhenReadInBackground_ShouldGiveEveryCheckOfTheClient()
    {
        var acme = await ReadAsync(_Operator, "acme");

        Assert.Multiple(() =>
        {
            Assert.That(acme.Vpn is { State: ClientVpnState.Up, Level: ClientCheckLevel.Ok, Tunnel: "acme-ipsec", PingReceived: 4, Source: "Semaphore" }, Is.True,
                $"VPN : {acme.Vpn.State} {acme.Vpn.Message}");
            Assert.That(acme.Vpn.CheckedAt, Is.Not.Null, "date de la dernière vérification");
            Assert.That(acme.Services.Services.Select(s => s.Family), Is.EquivalentTo(new[] { "Web", "Base" }));
            var web = acme.Services.Services.Single(s => s.Family == "Web");
            Assert.That(web.LastDownAt, Is.Not.Null, "dernière panne parmi les battements publiés");
            Assert.That(web.Uptime30d, Is.EqualTo(0.9993).Within(0.0001), "badge 30 jours");
            Assert.That(acme.Certificate is { DaysLeft: 23, Level: ClientCheckLevel.Warning, Host: "app.acme.example", DnsMatches: true }, Is.True,
                $"certificat : {acme.Certificate.DaysLeft} {acme.Certificate.DnsMessage}");
            Assert.That(acme.Firewall is { Added: 1, Changed: 0, Missing: 0, Level: ClientCheckLevel.Ok }, Is.True, acme.Firewall.Message);
            Assert.That(acme.Configuration.Lines.Select(l => (l.Name, l.Status)), Is.EqualTo(new[] { ("sql_edition", ConfigDriftStatus.Extra) }),
                acme.Configuration.Message);
            Assert.That(acme.Version is { Installed: "1.2.0", Latest: "1.2.0", UpdateAvailable: false, Channel.Name: "Stable" }, Is.True,
                $"{acme.Version.Installed} {acme.Version.Latest} {acme.Version.UpdateAvailable} {acme.Version.Channel}");
            Assert.That(acme.Disks.Disks.Single(d => d.Mount == "/var/lib/mysql").Level, Is.EqualTo(ClientCheckLevel.Warning), "base d'ACME à 88 %");
            Assert.That(acme.Disks.Disks.Any(d => d.Mount == "/run" || d.Mount == "System Reserved"), Is.False, "pseudo-volumes écartés");
            Assert.That(acme.Network.PublicIps.Select(e => e.Value), Is.EqualTo(new[] { "203.0.113.10" }));
            Assert.That(acme.Network.VmAddresses, Is.Not.Empty, "IP des VM par l'agent QEMU");
            Assert.That(acme.Maintenance is { Window: "mar,jeu 20:00-23:00", WindowText: "mardi et jeudi, 20:00 – 23:00" }, Is.True);
            Assert.That(acme.Maintenance.Contact, Does.Contain("n.roux@acme.example"), "contacts de l'environnement Semaphore (fiche sans contact)");
            Assert.That(acme.RestoreTest is { Days: 9, Level: ClientCheckLevel.Ok, WarningDays: 90, Message: null }, Is.True,
                $"test de restauration : {acme.RestoreTest.Days} {acme.RestoreTest.Message}");
            Assert.That(acme.Lines, Has.Count.EqualTo(8));
            Assert.That(acme.CanCheck, Is.True);
        });
    }

    [Test]
    public async Task Registry_WhenTheChecksReadTheVersion_ShouldGiveItBesideTheRegisteredOne()
    {
        await ReadAsync(_Operator, "acme");

        var acme = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).Single(c => c.Code == "acme");

        Assert.That(acme.InstalledVersion, Is.EqualTo("1.2.0"), "colonne Version du registre, comme l'accueil");
    }

    [Test]
    public async Task Get_ShouldShowTheIntendedDeviationsOfTheOtherClients()
    {
        var boreal = await ReadAsync(_Operator, "boreal");
        var delta = await ReadAsync(_Operator, "delta");
        var eole = await ReadAsync(_Operator, "eole");
        var iris = await ReadAsync(_Operator, "iris");
        var citadel = await ReadAsync(_Operator, "citadel");

        Assert.Multiple(() =>
        {
            Assert.That(boreal.Vpn is { State: ClientVpnState.TunnelDown, Level: ClientCheckLevel.Critical }, Is.True, "VPN de Boréal absent");
            Assert.That(boreal.Version is { Installed: "1.1.4", Latest: "1.2.0", UpdateAvailable: true }, Is.True, "mise à jour proposée");
            Assert.That(delta.Vpn is { State: ClientVpnState.PingFailed, PingReceived: 1, Level: ClientCheckLevel.Warning }, Is.True, "ping de Delta perdu en partie");
            Assert.That(delta.Configuration.Lines.Single(l => l.Status == ConfigDriftStatus.Missing).Name, Is.EqualTo("smtp_relay"));
            Assert.That(eole.Firewall is { Changed: 1, Missing: 1, Level: ClientCheckLevel.Warning }, Is.True, "règles d'Éole en écart");
            Assert.That(eole.Firewall.Rules.Single(r => r.Status == ClientFirewallRuleStatus.Changed).Ports, Is.EqualTo("80,443"));
            Assert.That(eole.Configuration.Lines.Single(l => l.Status == ConfigDriftStatus.Different) is { Name: "backup_retention", Model: "14", Client: "7" }, Is.True);
            Assert.That(iris.Vpn is { State: ClientVpnState.Unknown, TaskId: null }, Is.True, "jamais vérifié");
            Assert.That(iris.Vpn.Message, Does.Contain("Contrôler le tunnel VPN"));
            Assert.That(citadel.Certificate is { DaysLeft: 5, Level: ClientCheckLevel.Critical, DnsMatches: false }, Is.True, "certificat à 5 jours, DNS ailleurs");
            Assert.That(citadel.Disks.Level, Is.EqualTo(ClientCheckLevel.Ok), "disque de données de Citadelle à 78 %, sous le seuil orange");
            Assert.That(citadel.Version is { Installed: "2.2.0", Latest: "2.2.0", UpdateAvailable: false, Channel.Name: "Bêta" }, Is.True,
                "Bêta : la dernière de son canal");
            Assert.That(citadel.Version.Channels.Select(c => c.Version), Is.EqualTo(new[] { "1.2.0", "2.2.0" }), "dernière de chaque canal");
            Assert.That(boreal.RestoreTest is { Days: 124, Level: ClientCheckLevel.Warning }, Is.True, "test de restauration trop ancien");
            Assert.That(delta.RestoreTest is { Days: 97, Level: ClientCheckLevel.Warning }, Is.True, "le test récent en échec ne compte pas");
            Assert.That(iris.RestoreTest is { LastSuccess: null, Level: ClientCheckLevel.Unknown, Message: null }, Is.True, "jamais testé");
        });

        var accueil = await GetAsync<AccueilClientsDto>(_Operator, "/api/clients/accueil");
        Assert.Multiple(() =>
        {
            Assert.That(accueil.VpnDown, Is.GreaterThanOrEqualTo(1), "Boréal");
            Assert.That(accueil.CertificatesExpiring, Is.GreaterThanOrEqualTo(1), "Citadelle (et ACME une fois lu)");
            Assert.That(accueil.Clients.Single(c => c.Code == "boreal").Checks?.VpnState, Is.EqualTo(ClientVpnState.TunnelDown));
        });
    }

    [Test]
    public async Task Get_WhenTheRegistryChanges_ShouldFollowItWithoutWaitingForTheNextRead()
    {
        await ReadAsync(_Operator, "citadel");
        var citadel = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).Single(c => c.Code == "citadel");
        var original = new ClientUpsertRequest
        {
            Code = citadel.Code, Name = citadel.Name, DatacenterId = citadel.DatacenterId, Pool = citadel.Pool, SemaphoreProjectId = citadel.SemaphoreProjectId,
            SemaphoreEnvironmentId = citadel.SemaphoreEnvironmentId, GuacamoleGroup = citadel.GuacamoleGroup, UptimeFilter = citadel.UptimeFilter,
            AppVersion = citadel.AppVersion, Contact = citadel.Contact, MaintenanceWindow = citadel.MaintenanceWindow, Notes = citadel.Notes,
            Active = citadel.Active
        };
        try
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/citadel",
                original with { Contact = "Zoé Test, 06 39 98 33 44", MaintenanceWindow = "lun-ven 08:00-18:00", AppVersion = "2099.1.0" });

            var checks = await GetAsync<ClientChecksDto>(_Operator, "/api/clients/citadel/checks");

            Assert.Multiple(() =>
            {
                Assert.That(checks.Maintenance.Contact, Is.EqualTo("Zoé Test, 06 39 98 33 44"), "contact du registre, tout de suite");
                Assert.That(checks.Maintenance.Window, Is.EqualTo("lun-ven 08:00-18:00"));
                Assert.That(checks.Maintenance.InWindow, Is.Not.Null, "fenêtre comprise");
                Assert.That(checks.Version is { Installed: "2099.1.0", UpdateAvailable: false }, Is.True, "version de la fiche après une mise à jour");
            });
        }
        finally
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/citadel", original);
        }
    }

    [Test]
    public async Task Get_WhenTheFicheHasNoSemaphoreEnvironment_ShouldNotOfferToCheck()
    {
        var fjord = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).Single(c => c.Code == "fjord");
        var original = new ClientUpsertRequest
        {
            Code = fjord.Code, Name = fjord.Name, DatacenterId = fjord.DatacenterId, Pool = fjord.Pool, SemaphoreProjectId = fjord.SemaphoreProjectId,
            SemaphoreEnvironmentId = fjord.SemaphoreEnvironmentId, GuacamoleGroup = fjord.GuacamoleGroup, UptimeFilter = fjord.UptimeFilter,
            AppVersion = fjord.AppVersion, Contact = fjord.Contact, MaintenanceWindow = fjord.MaintenanceWindow, Notes = fjord.Notes, Active = fjord.Active
        };
        try
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord", original with { SemaphoreEnvironmentId = null });

            var checks = await GetAsync<ClientChecksDto>(_Operator, "/api/clients/fjord/checks");

            Assert.That(checks.CanCheck, Is.False, "sans environnement, « Vérifier » est refusé : pas de bouton");
        }
        finally
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord", original);
        }
    }

    [Test]
    public async Task Get_WhenTheVersionIsClearedFromTheFiche_ShouldNotKeepTheOneOfTheLastRead()
    {
        var fjord = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).Single(c => c.Code == "fjord");
        var original = new ClientUpsertRequest
        {
            Code = fjord.Code, Name = fjord.Name, DatacenterId = fjord.DatacenterId, Pool = fjord.Pool, SemaphoreProjectId = fjord.SemaphoreProjectId,
            SemaphoreEnvironmentId = fjord.SemaphoreEnvironmentId, GuacamoleGroup = fjord.GuacamoleGroup, UptimeFilter = fjord.UptimeFilter,
            AppVersion = fjord.AppVersion, Contact = fjord.Contact, MaintenanceWindow = fjord.MaintenanceWindow, Notes = fjord.Notes, Active = fjord.Active
        };
        var service = _Api.Services.GetRequiredService<IClientChecksService>();
        try
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord", original with { SemaphoreEnvironmentId = null, AppVersion = "2099.9.0" });
            await service.RefreshAsync("fjord", CancellationToken.None);
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord", original with { SemaphoreEnvironmentId = null, AppVersion = null });

            var checks = await GetAsync<ClientChecksDto>(_Operator, "/api/clients/fjord/checks");
            var row = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).Single(c => c.Code == "fjord");
            var accueil = await GetAsync<AccueilClientsDto>(_Admin, "/api/clients/accueil");

            Assert.Multiple(() =>
            {
                // Page without version: that of the "fjord" Semaphore environment read (or "—"), never the old value of the page.
                Assert.That(checks.Version.Installed, Is.Not.EqualTo("2099.9.0"), "fiche");
                Assert.That(row.InstalledVersion, Is.Not.EqualTo("2099.9.0"), "Registre");
                Assert.That(accueil.Clients.Single(c => c.Code == "fjord").AppVersion, Is.Not.EqualTo("2099.9.0"), "Accueil");
            });
        }
        finally
        {
            await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord", original);
            await service.RefreshAsync("fjord", CancellationToken.None);
        }
    }

    [Test]
    public async Task Get_WhenTheClientIsDeactivated_ShouldStillBeReadForItsFiche()
    {
        await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/mistral/active", new ClientActiveRequest { Active = false });

        var mistral = await ReadAsync(_Operator, "mistral");

        Assert.That(mistral is { Pending: false, Code: "mistral" }, Is.True, "pas de « première lecture en cours » sans fin");
    }

    // ------------------------------------------------------------------------------------------- Check

    [Test]
    public async Task Check_WhenDatacenterIsArmed_ShouldLaunchTheVpnTemplateAuditItAndReadItsResult()
    {
        await ReadAsync(_Operator, "acme");
        var before = _Services.Services.GetRequiredService<FakeSemaphoreState>().LaunchedTaskIds.ToHashSet();

        // Production, not armed (arming holds for the datacenter: another test may have armed it): refusal traced.
        (await _Operator.DeleteAsync("/api/clients/acme/arming")).Dispose();

        using (var locked = await _Operator.PostAsJsonAsync("/api/clients/acme/checks", new ClientCheckRequest { Scope = ClientCheckScope.Vpn }, ApiFactory.Json))
        {
            Assert.That(locked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await ErrorAsync(locked))?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        }

        await ArmClientAsync(_Operator, "acme");
        var launched = await SendAsync<ClientChecksDto>(_Operator, HttpMethod.Post, "/api/clients/acme/checks", new ClientCheckRequest { Scope = ClientCheckScope.Vpn });
        var newTask = _Services.Services.GetRequiredService<FakeSemaphoreState>().LaunchedTaskIds.Except(before).Single();
        var done = await WaitAsync(_Operator, "acme", c => !c.Running && c.Vpn.TaskId == newTask);
        var audit = (await AuditAsync(AuditActions.ClientCheck)).Where(a => a.EntityId == "acme").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(launched.CheckedBy, Is.EqualTo("marc.metz"));
            Assert.That(done.Vpn.State, Is.EqualTo(ClientVpnState.Up), "résultat lu dans le journal de la nouvelle tâche");
            Assert.That(audit.Any(a => !a.Success && a.Details!.Contains("refusée", StringComparison.Ordinal)), Is.True, "refus tracé");
            Assert.That(audit.Any(a => a.Success && a.Details!.Contains("Contrôler le tunnel VPN", StringComparison.Ordinal)), Is.True, "lancement tracé");
        });
    }

    [Test]
    public async Task Check_WhenAll_ShouldLaunchBothTemplates()
    {
        await ArmClientAsync(_Operator, "eole");
        var state = _Services.Services.GetRequiredService<FakeSemaphoreState>();
        var before = state.LaunchedTaskIds.ToHashSet();

        var checks = await SendAsync<ClientChecksDto>(_Operator, HttpMethod.Post, "/api/clients/eole/checks", new ClientCheckRequest { Scope = ClientCheckScope.All });

        Assert.Multiple(() =>
        {
            Assert.That(state.LaunchedTaskIds.Except(before).Count(), Is.EqualTo(2), "VPN et pare-feu");
            Assert.That(checks.Pending, Is.False, "client relu aussitôt");
            Assert.That(checks.Lines, Has.Count.EqualTo(8));
        });
    }

    // ------------------------------------------------------------------------------------------- Scope

    [Test]
    public async Task Access_ShouldFollowTheScopeOfThePerson()
    {
        var acme = await ReadAsync(_SupportAcme, "acme");
        using var boreal = await _SupportAcme.GetAsync("/api/clients/boreal/checks");
        using var partial = await _ConsultantVm.GetAsync("/api/clients/acme/checks");
        using var partialCheck = await _ConsultantVm.PostAsJsonAsync("/api/clients/acme/checks", new ClientCheckRequest(), ApiFactory.Json);
        var denied = (await AuditAsync(AuditActions.AccessDenied)).Where(a => a.EntityId == "client:acme").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(acme.CanCheck, Is.True, "Support client : Opérer les clients sur ACME");
            Assert.That(boreal.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "autre client : inconnu");
            Assert.That(partial.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "vue partielle : contrôles du client entier non montrés");
            Assert.That(partialCheck.StatusCode, Is.AnyOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden));
            Assert.That(denied, Is.Not.Empty, "tentative tracée");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Client checks, reread until the end of their first background read.</summary>
    private static Task<ClientChecksDto> ReadAsync(HttpClient client, string code) => WaitAsync(client, code, c => !c.Pending);

    private static async Task<ClientChecksDto> WaitAsync(HttpClient client, string code, Func<ClientChecksDto, bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var checks = await GetAsync<ClientChecksDto>(client, $"/api/clients/{code}/checks");
            if (done(checks))
                return checks;
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(60)), $"contrôles de {code} jamais prêts");
            await Task.Delay(200);
        }
    }

    private static async Task ArmClientAsync(HttpClient client, string code)
    {
        var url = $"/api/clients/{code}/arming";
        var challenge = await client.GetChallengeAsync(url);
        var (_, body) = await client.PostArmAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action)
    {
        await using var scope = _Api.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { Action = action, PageSize = 500 }, CancellationToken.None);
        return page.Items;
    }

    private async Task<HttpClient> PersonAsync(string login, string role, ScopeType scope, string? scopeId)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = login, Email = login + "@example.com" });
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role, ScopeType = scope, ScopeId = scopeId
        });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private static async Task<ErrorDetail?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error;

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, name, roles));
        _Clients.Add(client);
        return client;
    }

    /// <summary>Same token as LocalApiTokenProvider on the interface side.</summary>
    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    /// <summary>Test DNS: no network call.</summary>
    private sealed class FakeResolver : IHostAddressResolver
    {
        public Task<IReadOnlyList<string>> ResolveAsync(string host, CancellationToken ct) => host switch
        {
            "app.acme.example" => Task.FromResult<IReadOnlyList<string>>(["203.0.113.10"]),
            "app.citadel.example" => Task.FromResult<IReadOnlyList<string>>(["198.51.100.250"]),
            _ => Task.FromException<IReadOnlyList<string>>(new SocketException((int)SocketError.HostNotFound))
        };
    }
}
