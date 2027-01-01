using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Clients area end to end against the fake Metz cluster (seed 3) and the fake Semaphore, Guacamole and Uptime Kuma, with real
///     accounts (Local mode): import of the pools into the register, home and page filtered by scope (an ACME support only sees ACME),
///     operations on the client's VMs only (arming, audit), client's Guacamole and probes, history, Permissions page.
/// </summary>
[TestFixture]
public sealed class ClientsIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const string SemaphoreToken = "jeton-semaphore-clients";
    private const string GuacamolePassword = "mot de passe Guacamole";
    private const string ServicesUrl = "http://fake-services.test";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private DatacenterDto _Metz = null!;
    private HttpClient _Admin = null!;

    /// <summary>Client support assigned to the single client "acme".</summary>
    private HttpClient _SupportAcme = null!;

    /// <summary>Consultant who only sees VM 5001 (ACME database).</summary>
    private HttpClient _ConsultantVm = null!;

    /// <summary>Client operator on everything: holds the register.</summary>
    private HttpClient _Operator = null!;

    private ClientImportPreviewDto _Preview = null!;
    private ClientImportResultDto _Imported = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(20), GuacamoleUser = "wilco",
            GuacamolePassword = GuacamolePassword
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();

        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        }) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakeMetzAsync();
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Metz = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));

        await SaveIntegrationAsync(IntegrationType.Semaphore, new IntegrationUpsertRequest
        {
            Enabled = true, Url = ServicesUrl + "/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
        });
        await SaveIntegrationAsync(IntegrationType.Guacamole, new IntegrationUpsertRequest
        {
            Enabled = true, Url = ServicesUrl + "/guacamole", Username = "wilco", Secret = GuacamolePassword,
            Options = new IntegrationOptions { PublicUrl = "https://guacamole.example.com/guacamole" }
        });
        await SaveIntegrationAsync(IntegrationType.UptimeKuma, new IntegrationUpsertRequest
        {
            Enabled = true, Url = ServicesUrl + "/kuma", Options = new IntegrationOptions { StatusPages = [FakeUptimeKumaState.Slug] }
        });

        // A pool without VMs: ignored by the import.
        using (var pve = _Factory.CreateFakePveClient())
        {
            var created = await pve.PostAsync("api2/json/pools", new FormUrlEncodedContent(new Dictionary<string, string> { ["poolid"] = "vide", ["comment"] = "Pool vide" }));
            Assert.That(created.IsSuccessStatusCode, Is.True);
        }

        _Preview = await GetAsync<ClientImportPreviewDto>(_Admin, $"/api/clients-registry/import/{_Metz.Id}");
        _Imported = await SendAsync<ClientImportResultDto>(_Admin, HttpMethod.Post, "/api/clients-registry/import",
            new ClientImportRequest { DatacenterId = _Metz.Id });

        _SupportAcme = await PersonAsync("support.acme", "Sam Acme", Profiles.SupportClient, ScopeType.Client, "acme");
        _ConsultantVm = await PersonAsync("conso.vm", "Chloé Vm", Profiles.SupportClient, ScopeType.Vm, $"{_Metz.Id}/5001");
        _Operator = await PersonAsync("marc.metz", "Marc Metz", Profiles.OperateurClient, ScopeType.All, null);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Detail_WhenOnlyOneVmIsSeen_ShouldHideThePeopleTheNotesAndTheVersions()
    {
        var before = (await GetAsync<IReadOnlyList<ClientDto>>(_Admin, "/api/clients-registry")).Single(c => c.Code == "acme");
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.Clients.Where(c => c.Code == "acme").ExecuteUpdateAsync(s => s.SetProperty(c => c.Contact, "Ada, 555 0100").SetProperty(c => c.Notes, "En renouvellement"));
        try
        {
            async Task<string?[]> SeenAsync(HttpClient person)
            {
                var choice = (await GetAsync<IReadOnlyList<ClientChoiceDto>>(person, "/api/clients")).Single(c => c.Code == "acme");
                var home = (await GetAsync<AccueilClientsDto>(person, "/api/clients/accueil")).Clients.Single(c => c.Code == "acme");
                var page = (await GetAsync<ClientDetailDto>(person, "/api/clients/acme")).Client;
                return [choice.Contact, home.AppVersion, page.Contact, page.Notes, page.AppVersion];
            }

            var (whole, one) = (await SeenAsync(_SupportAcme), await SeenAsync(_ConsultantVm));

            Assert.Multiple(() =>
            {
                Assert.That(whole, Has.None.Null, "seen with a right on the client");
                Assert.That(one, Is.All.Null, "a right on one of its VMs says nothing of the whole client");
            });
        }
        finally
        {
            await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            await db.Clients.Where(c => c.Code == "acme").ExecuteUpdateAsync(s => s.SetProperty(c => c.Contact, before.Contact).SetProperty(c => c.Notes, before.Notes));
        }
    }

    // ------------------------------------------------------------------------------------------- Registre

    [Test]
    public void Import_WhenMetzPoolsAreRead_ShouldCreateEveryClientMatchedWithSemaphore()
    {
        var status = _Preview.Items.ToDictionary(i => i.Pool, i => i.Status);
        var acme = _Imported.Created.Single(c => c.Code == "acme");

        Assert.Multiple(() =>
        {
            Assert.That(_Imported.Created.Select(c => c.Code), Is.EquivalentTo(FakePveState.MetzClients.Select(c => c.Code)));
            Assert.That(status["labo"], Is.EqualTo(ClientImportStatus.Excluded), "pool du labo exclu");
            Assert.That(status["vide"], Is.EqualTo(ClientImportStatus.Empty), "pool sans VM ignoré");
            Assert.That(_Preview.Items.Single(i => i.Pool == "vide").Reason, Is.EqualTo("sans VM : ignoré"), "raison dans la ligne");
            Assert.That(_Preview.Hint, Is.EqualTo(ClientImportHint.None));
            Assert.That(_Preview.SemaphoreConfigured, Is.True);
            Assert.That(_Preview.SemaphoreError, Is.Null);
            Assert.That(acme is { Name: "ACME Industrie", Pool: "acme", AppVersion: "1.2.0", SemaphoreEnvironmentName: "acme", SemaphoreProjectId: 1 },
                Is.True, "raison sociale du pool, environnement Semaphore et version rapprochés");
            Assert.That(_Imported.Created.Single(c => c.Code == "delta").AppVersion, Is.EqualTo("1.0.7"));
        });
    }

    [Test]
    public async Task Import_WhenRunAgain_ShouldCreateNothingAndShowKnownClients()
    {
        var again = await SendAsync<ClientImportResultDto>(_Admin, HttpMethod.Post, "/api/clients-registry/import",
            new ClientImportRequest { DatacenterId = _Metz.Id, Pools = ["acme", "labo"] });
        var preview = await GetAsync<ClientImportPreviewDto>(_Admin, $"/api/clients-registry/import/{_Metz.Id}");
        var audit = await AuditAsync("ClientImport");

        Assert.Multiple(() =>
        {
            Assert.That(again.Created, Is.Empty);
            Assert.That(again.Skipped, Is.EquivalentTo(new[]
            {
                new ClientImportSkippedDto("acme", "déjà au registre"), new ClientImportSkippedDto("labo", "labo : exclu")
            }), "écartés, avec leur raison");
            Assert.That(preview.Items.Where(i => i.VmCount > 0).Select(i => i.Status), Is.All.EqualTo(ClientImportStatus.Known));
            Assert.That(audit.Select(a => a.EntityId), Is.SupersetOf(new[] { "acme", "fjord" }), "chaque import tracé, au nom du client");
        });
    }

    [Test]
    public async Task Registry_WhenCallerIsSupportOrOperator_ShouldBeReservedToTheRegistryFunction()
    {
        var support = await _SupportAcme.GetAsync("/api/clients-registry");
        var operatorList = await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry");

        Assert.Multiple(() =>
        {
            Assert.That(support.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "support : pas de registre");
            Assert.That(operatorList, Has.Count.GreaterThanOrEqualTo(6), "Opérateur client : registre");
        });
    }

    [Test]
    public async Task Update_WhenClientIsDeactivatedThenReactivated_ShouldLeaveTheWilcoAndBeAudited()
    {
        var eole = (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "eole");
        var request = Upsert(eole) with { Contact = "Paul Vent, 06 39 98 00 00", Active = false };
        var updated = await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/eole", request);
        var accueil = await GetAsync<AccueilClientsDto>(_Admin, "/api/clients/accueil");
        var detail = await GetAsync<ClientDetailDto>(_Admin, "/api/clients/eole");
        await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/eole", request with { Active = true });
        var audit = await AuditAsync("ClientDeactivate");
        var changes = await AuditAsync("ClientUpdate");

        Assert.Multiple(() =>
        {
            Assert.That(updated is { Active: false, Contact: "Paul Vent, 06 39 98 00 00", UpdatedBy: "marc.metz" }, Is.True);
            Assert.That(accueil.Clients.Select(c => c.Code), Does.Not.Contain("eole"), "client désactivé : hors de wilco");
            Assert.That(detail.Client.Active, Is.False, "fiche gardée");
            Assert.That(audit.Any(a => a.EntityId == "eole"), Is.True);
            Assert.That(changes.Any(a => a.EntityId == "eole" && a.Details!.Contains("Contact : vide → renseigné", StringComparison.Ordinal)), Is.True,
                "avant → après, sans recopier le contact");
        });
    }

    [Test]
    public async Task Create_WhenPoolIsMissingOrTaken_ShouldBeRefused()
    {
        var missing = await _Operator.PostAsJsonAsync("/api/clients-registry", new ClientUpsertRequest
        {
            Code = "gamma", Name = "Gamma Conseil", DatacenterId = _Metz.Id, Pool = "gamma"
        }, ApiFactory.Json);
        var taken = await _Operator.PostAsJsonAsync("/api/clients-registry", new ClientUpsertRequest
        {
            Code = "acme2", Name = "ACME bis", DatacenterId = _Metz.Id, Pool = "acme"
        }, ApiFactory.Json);
        var invalid = await _Operator.PostAsJsonAsync("/api/clients-registry", new ClientUpsertRequest
        {
            Code = "Gamma!", Name = "Gamma Conseil", DatacenterId = _Metz.Id, Pool = "gamma"
        }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await ErrorAsync(missing))?.Message, Does.Contain("n'existe pas sur Metz"));
            Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(taken))?.Message, Does.Contain("ACME Industrie"));
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task Create_WhenThePartnerCodeIsTaken_ShouldBeRefusedAsAConflict()
    {
        // A partner could not take a client's code, but a client could take a partner's (two pages with the same code).
        _Factory.FakePveState.CreatePool("code-partage", "");
        var partner = await _Admin.PostAsJsonAsync("/api/clients-registry/partners", new PartnerUpsertRequest { Code = "code-partage", Name = "Partage Conseil" }, ApiFactory.Json);
        var client = await _Admin.PostAsJsonAsync("/api/clients-registry", new ClientUpsertRequest
        {
            Code = "code-partage", Name = "Partage SA", DatacenterId = _Metz.Id, Pool = "code-partage"
        }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(partner.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(client.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(client))?.Message, Does.Contain("code-partage"));
        });
    }

    [Test]
    public async Task CreatePartner_WhenSeveralRequestsUseTheSameCodeAtOnce_ShouldAnswerOneOkAndConflictsForTheRest()
    {
        // The losers of the race pass the preliminary check then hit the primary key (23505): 409, never an internal error.
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            _Admin.PostAsJsonAsync("/api/clients-registry/partners", new PartnerUpsertRequest { Code = "course-partenaire", Name = "Course Conseil" }, ApiFactory.Json)));
        var errors = new List<string?>();
        foreach (var lost in answers.Where(a => a.StatusCode != HttpStatusCode.OK))
            errors.Add((await ErrorAsync(lost))?.Message);

        Assert.Multiple(() =>
        {
            Assert.That(answers.Count(a => a.StatusCode == HttpStatusCode.OK), Is.EqualTo(1), "un seul partenaire créé");
            Assert.That(answers.Count(a => a.StatusCode == HttpStatusCode.Conflict), Is.EqualTo(5), "les cinq autres : 409");
            Assert.That(errors, Is.All.Not.Contain("pk_partners").And.Not.Contain("23505").And.Not.Contain("partners"), "aucun détail de la base");
        });
    }

    [Test]
    public async Task Rights_WhenRegistryIsFilled_ShouldProposeItsClientsAndRefuseAnUnknownCode()
    {
        var user = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "zoe.client", DisplayName = "Zoé Client" });
        var choices = await GetAsync<IReadOnlyList<ClientChoiceDto>>(_Admin, "/api/rights/clients");
        var unknown = await _Admin.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.User.Id, Profile = Profiles.SupportClient, ScopeType = ScopeType.Client, ScopeId = "fantome"
        }, ApiFactory.Json);
        var known = await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.User.Id, Profile = Profiles.SupportClient, ScopeType = ScopeType.Client, ScopeId = "boreal"
        });

        Assert.Multiple(async () =>
        {
            Assert.That(choices.Select(c => c.Code), Is.SupersetOf(new[] { "acme", "boreal", "citadel", "delta", "eole", "fjord" }));
            Assert.That(choices.Single(c => c.Code == "boreal") is { Name: "Boréal Distribution", DatacenterName: "Metz" }, Is.True);
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "client absent du registre");
            Assert.That((await ErrorAsync(unknown))?.Message, Does.Contain("fantome"));
            Assert.That(known.ScopeLabel, Is.EqualTo("Boréal Distribution"), "libellé tiré du registre");
        });
    }

    [Test]
    public async Task DeleteSheet_WhenRightsTargetTheClient_ShouldRemoveThemSoASheetRecreatedWithTheSameCodeIsNotSeen()
    {
        // The "A client" rights given on a deleted page stayed and saw the page recreated under the same code.
        _Factory.FakePveState.CreatePool("suppr", "");
        var sheet = new ClientUpsertRequest { Code = "suppr", Name = "Suppr Conseil", DatacenterId = _Metz.Id, Pool = "suppr" };
        await SendAsync<ClientDto>(_Admin, HttpMethod.Post, "/api/clients-registry", sheet);
        var support = await PersonAsync("support.suppr", "Support Suppr", Profiles.SupportClient, ScopeType.Client, "suppr");
        var seenBefore = await support.GetAsync("/api/clients/suppr");
        await _Admin.ArmAsync(_Metz.Id);

        var deleted = await _Admin.DeleteAsync("/api/clients-registry/suppr?confirm=Suppr%20Conseil");
        await SendAsync<ClientDto>(_Admin, HttpMethod.Post, "/api/clients-registry", sheet with { Name = "Autre société" });
        var seenAfter = await support.GetAsync("/api/clients/suppr");
        var assignments = await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments");

        Assert.Multiple(() =>
        {
            Assert.That(seenBefore.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(seenAfter.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "fiche recréée : pas vue par le droit de l'ancienne");
            Assert.That(assignments.Any(a => a is { ScopeType: ScopeType.Client, ScopeId: "suppr" }), Is.False, "droit retiré avec la fiche");
        });
    }

    [Test]
    public async Task DeleteSheet_WhenAPortalAccountIsAttached_ShouldBeRefusedUntilTheAccountIsRemoved()
    {
        _Factory.FakePveState.CreatePool("pdel", "");
        await SendAsync<ClientDto>(_Admin, HttpMethod.Post, "/api/clients-registry",
            new ClientUpsertRequest { Code = "pdel", Name = "Pdel Conseil", DatacenterId = _Metz.Id, Pool = "pdel" });
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.ClientDirectoryAccounts.Add(new ClientDirectoryAccountRow
            {
                ClientCode = "pdel", GroupId = "groupe-pdel", GroupName = "pdel", AccountId = "compte-pdel", Email = "contact@example.com", UpdatedBy = "test"
            });
            await db.SaveChangesAsync();
        }

        await _Admin.ArmAsync(_Metz.Id);
        var refused = await _Admin.DeleteAsync("/api/clients-registry/pdel?confirm=Pdel%20Conseil");
        var kept = await _Admin.GetAsync("/api/clients/pdel");
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.ClientDirectoryAccounts.Where(r => r.ClientCode == "pdel").ExecuteUpdateAsync(s => s.SetProperty(r => r.AccountId, (string?)null));
        var deleted = await _Admin.DeleteAsync("/api/clients-registry/pdel?confirm=Pdel%20Conseil");

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(refused))?.Message, Does.Contain("portail"));
            Assert.That(kept.StatusCode, Is.EqualTo(HttpStatusCode.OK), "fiche gardée");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK), "compte retiré : la fiche se supprime");
        });
    }

    [Test]
    public async Task Mcp_WhenTheAccountOnlyHoldsClientRoles_ShouldServeTheClientToolsOfItsClientOnly()
    {
        var created = await _SupportAcme.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "mcp-clients", Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        var token = (await ReadAsync<ApiTokenCreatedDto>(created)).Token;
        var http = _Factory.CreateClient();
        await using var mcp = await ModelContextProtocol.Client.McpClient.CreateAsync(new ModelContextProtocol.Client.HttpClientTransport(
            new ModelContextProtocol.Client.HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
            }, http, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, ownsHttpClient: true));
        async Task<(bool Error, string Text)> Call(string tool, Dictionary<string, object?> arguments)
        {
            try
            {
                var result = await mcp.CallToolAsync(tool, arguments);
                return (result.IsError == true, string.Concat(result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text)));
            }
            catch (ModelContextProtocol.McpException ex)
            {
                return (true, ex.Message);
            }
        }

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).ToList();
        var own = await Call("get_client", new Dictionary<string, object?> { ["code"] = "acme" });
        var foreign = await Call("get_client", new Dictionary<string, object?> { ["code"] = "boreal" });
        var infra = await Call("list_datacenters", []);

        Assert.Multiple(() =>
        {
            Assert.That(tools, Does.Contain("get_client"), "outils du client servis");
            Assert.That(tools, Has.None.EqualTo("list_datacenters").And.None.EqualTo("list_templates"), "ni infrastructure ni labo");
            Assert.That(own.Error, Is.False, own.Text);
            Assert.That(foreign.Text, Does.Contain("introuvable"), "client hors périmètre : introuvable");
            Assert.That(infra.Error, Is.True, "outil d'infrastructure refusé");
        });
    }

    // ------------------------------------------------------------------------------------------- wilco and page

    [Test]
    public async Task Wilco_WhenAdminReadsIt_ShouldShowEveryClientWithItsAlerts()
    {
        var accueil = await GetAsync<AccueilClientsDto>(_Admin, "/api/clients/accueil");
        var byCode = accueil.Clients.ToDictionary(c => c.Code);

        Assert.Multiple(() =>
        {
            Assert.That(byCode.Keys, Is.SupersetOf(new[] { "acme", "boreal", "citadel", "delta", "fjord" }));
            Assert.That(byCode["acme"] is { VmTotal: 3, VmRunning: 3, DatacenterName: "Metz" }, Is.True, "ACME : serveur, base, serveur web");
            // ACME database at 88% (fake Proxmox): "Disk full", present as soon as the client checks have been read (depending on test order).
            Assert.That(byCode["acme"].Alerts.All(a => a is { Kind: ClientAlertKind.DiskFull, Subject: "acme-db-01", Message: "/var/lib/mysql" }), Is.True,
                "ACME : seulement le disque de la base, jamais une autre alerte");
            Assert.That(byCode["boreal"].Alerts.Select(a => a.Kind), Is.EqualTo(new[] { ClientAlertKind.BackupOld, ClientAlertKind.BackupOld }),
                "sauvegardes de 9 jours (seuil de la Santé : 7)");
            Assert.That(byCode["delta"].Alerts.Single() is { Kind: ClientAlertKind.VmStopped, Subject: "delta-web-01" }, Is.True);
            Assert.That(byCode["delta"] is { VmRunning: 2, VmTotal: 3 }, Is.True);
            Assert.That(byCode["fjord"].Alerts.Single() is { Kind: ClientAlertKind.BackupMissing, Subject: "fjord-db-01" }, Is.True);
            Assert.That(byCode["citadel"].Alerts.Single().Kind, Is.EqualTo(ClientAlertKind.MonitorDown), "sonde Uptime Kuma en panne");
            Assert.That(byCode["citadel"].Uptime is { Status: UptimeStatus.Down, Total: 2, Up: 1 }, Is.True);
            Assert.That(byCode["acme"].LastUpdate, Is.Not.Null, "dernière tâche « Mettre à jour » réussie");
            Assert.That(byCode["acme"].LastUpdateTemplate, Is.EqualTo("Mettre à jour l'application"));
            Assert.That(accueil is { SemaphoreConfigured: true, UptimeConfigured: true, Notes.Count: 0 }, Is.True);
            // The total also counts the down VPN and the expiring certificate, which are not in the client's alerts: depending on the checks present.
            Assert.That(accueil.Alerts, Is.EqualTo(accueil.Clients.Sum(c => c.Alerts.Count) + accueil.VpnDown + accueil.CertificatesExpiring));
        });
    }

    [Test]
    public async Task Wilco_WhenSupportIsGivenAcmeOnly_ShouldShowAcmeAlone()
    {
        var accueil = await GetAsync<AccueilClientsDto>(_SupportAcme, "/api/clients/accueil");
        var other = await _SupportAcme.GetAsync("/api/clients/boreal");
        var otherHistory = await _SupportAcme.GetAsync("/api/clients/boreal/history");

        Assert.Multiple(() =>
        {
            Assert.That(accueil.Clients.Select(c => c.Code), Is.EqualTo(new[] { "acme" }));
            Assert.That(accueil is { VmTotal: 3, VmRunning: 3 }, Is.True, "résumé compté sur ses clients");
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "un autre client n'existe pas pour lui");
            Assert.That(otherHistory.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Wilco_WhenOnlyOneVmIsGiven_ShouldShowTheClientWithThatVm()
    {
        var accueil = await GetAsync<AccueilClientsDto>(_ConsultantVm, "/api/clients/accueil");
        var detail = await GetAsync<ClientDetailDto>(_ConsultantVm, "/api/clients/acme");
        var guacamole = await GetAsync<ClientGuacamoleDto>(_ConsultantVm, "/api/clients/acme/guacamole");
        var otherVm = await _ConsultantVm.PostAsJsonAsync("/api/clients/acme/vms/5000/power", new ClientPowerRequest { Action = PowerAction.Reboot },
            ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(accueil.Clients.Single() is { Code: "acme", Partial: true, VmTotal: 1 }, Is.True);
            Assert.That(detail.Vms.Select(v => v.VmId), Is.EqualTo(new[] { 5001 }));
            Assert.That(detail is { Partial: true, CanOperate: true, CanEdit: false }, Is.True);
            Assert.That(guacamole.Connections.Select(c => c.Connection.Name), Is.EqualTo(new[] { "acme-db-01 (SSH)" }), "la connexion de sa VM seulement");
            Assert.That(otherVm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "une autre VM du client");
        });
    }

    // ------------------------------------------------------------------------------------------- Alertes

    [Test]
    public async Task Alerts_WhenAdminReadsThem_ShouldListTheHomeAlertsOldestFirstWithTheirTab()
    {
        var accueil = await GetAsync<AccueilClientsDto>(_Admin, "/api/clients/accueil");
        var alerts = await GetAsync<ClientAlertsDto>(_Admin, "/api/clients/alerts");
        var count = await GetAsync<ClientAlertsDto>(_Admin, "/api/clients/alerts?count=true");
        // What the users see (failing probe, down VPN) first, then the rest, oldest first.
        var felt = alerts.Items.TakeWhile(i => i.Label == global::Entities.Resources.Messages.ClientProblem_VpnDown || i.Label.EndsWith(" en panne", StringComparison.Ordinal))
            .ToList();
        var rest = alerts.Items.Skip(felt.Count).ToList();
        var known = rest.TakeWhile(i => i.Since is not null).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(alerts.Items, Has.Count.EqualTo(accueil.Alerts), "même nombre à l'accueil et sur la page Alertes");
            Assert.That(felt, Is.Not.Empty, "la panne de Citadelle en tête");
            Assert.That(count.Items, Has.Count.EqualTo(alerts.Items.Count), "même compte pour la pastille du menu");
            Assert.That(alerts.Items.Single(i => i.Code == "delta" && i.Category == ClientAlertCategory.VmStopped) is { Subject: "delta-web-01", Tab: "synthese" },
                Is.True);
            Assert.That(alerts.Items.Where(i => i.Code == "boreal").Select(i => i.Category), Is.All.EqualTo(ClientAlertCategory.Backup));
            Assert.That(alerts.Items.Single(i => i.Code == "citadel") is { Category: ClientAlertCategory.Check, Tab: "controles" }, Is.True, "sonde en panne");
            Assert.That(known.Select(i => i.Since), Is.Ordered, "la plus vieille d'abord");
            Assert.That(rest.Skip(known.Count).All(i => i.Since is null), Is.True, "début inconnu : ensuite");
        });
    }

    [Test]
    public async Task Alerts_WhenSupportIsGivenAcmeOnly_ShouldShowNoOtherClient()
    {
        var alerts = await GetAsync<ClientAlertsDto>(_SupportAcme, "/api/clients/alerts");

        Assert.That(alerts.Items.Select(i => i.Code), Is.All.EqualTo("acme"));
    }

    [Test]
    public async Task Alerts_WhenCallerHasNoClientsSpace_ShouldBeForbidden()
    {
        var labo = Client("local:labo", "labo", [UserRoles.WilcoLabo]);

        var response = await labo.GetAsync("/api/clients/alerts");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Detail_WhenSupportOpensAcme_ShouldShowItsVmsBackupsAndRights()
    {
        var detail = await GetAsync<ClientDetailDto>(_SupportAcme, "/api/clients/acme");
        var appVm = detail.Vms.Single(v => v.VmId == 5000);

        Assert.Multiple(() =>
        {
            Assert.That(detail.Client is { Name: "ACME Industrie", AppVersion: "1.2.0" }, Is.True);
            Assert.That(detail.Datacenter.Name, Is.EqualTo("Metz"));
            Assert.That(detail.Vms.Select(v => v.Name), Is.EqualTo(new[] { "acme-app-01", "acme-db-01", "acme-web-01" }));
            Assert.That(appVm is { Role: "Application", IsRunning: true, CanOperate: true, BackupExpected: true }, Is.True);
            Assert.That(appVm.LastBackup?.Storage, Is.EqualTo("pbs"), "dernière sauvegarde, tous stockages confondus");
            Assert.That(appVm.AllowedActions, Is.EquivalentTo(new[] { PowerAction.Reboot, PowerAction.Shutdown }), "démarrer, redémarrer, arrêter proprement");
            Assert.That(appVm.IpAddresses, Is.Not.Empty, "adresse lue par l'agent");
            Assert.That(detail is { CanAccess: true, CanOperate: true, CanEdit: false }, Is.True);
        });
    }

    [Test]
    public async Task Guacamole_WhenConfigured_ShouldListOnlyTheConnectionsOfTheClient()
    {
        var acme = await GetAsync<ClientGuacamoleDto>(_SupportAcme, "/api/clients/acme/guacamole");
        var monitors = await GetAsync<ClientMonitorsDto>(_SupportAcme, "/api/clients/acme/monitors");

        Assert.Multiple(() =>
        {
            Assert.That(acme.State, Is.EqualTo(ClientConnectorState.Ok));
            Assert.That(acme.Connections.Select(c => c.Connection.Name), Is.EquivalentTo(new[] { "acme-db-01 (SSH)", "acme-web-01 (SSH)", "acme-app-01 (RDP)" }));
            Assert.That(acme.Connections.All(c => c.Url!.StartsWith("https://guacamole.example.com/guacamole/#/client/", StringComparison.Ordinal)), Is.True,
                "lien client du connecteur, sans jeton");
            Assert.That(monitors.State, Is.EqualTo(ClientConnectorState.Ok));
            Assert.That(monitors.Monitors.Select(m => m.Name), Is.EquivalentTo(new[] { "acme · app", "acme · MariaDB" }));
        });
    }

    [Test]
    public async Task Guacamole_WhenCallerOnlySeesTheClient_ShouldBeRefused()
    {
        var viewer = await PersonAsync("lecteur.acme", "Léo Lecteur", await ViewerRoleAsync(), ScopeType.Client, "acme");

        var refused = await viewer.GetAsync("/api/clients/acme/guacamole");
        var detail = await GetAsync<ClientDetailDto>(viewer, "/api/clients/acme");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "« Guacamole » manquant");
            Assert.That(detail is { CanAccess: false, CanOperate: false }, Is.True);
        });
    }

    // ------------------------------------------------------------------------------------------- Operations

    [Test]
    public async Task Power_WhenSupportTargetsAnotherClientVm_ShouldBeRefusedAndAudited()
    {
        var viaAcme = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/vms/5010/power", new ClientPowerRequest { Action = PowerAction.Reboot },
            ApiFactory.Json);
        var viaBoreal = await _SupportAcme.PostAsJsonAsync("/api/clients/boreal/vms/5010/power", new ClientPowerRequest { Action = PowerAction.Reboot },
            ApiFactory.Json);
        var infra = await _SupportAcme.PostAsJsonAsync($"/api/datacenters/{_Metz.Id}/guests/5010/power", new PowerRequest { Action = PowerAction.Reboot },
            ApiFactory.Json);
        var denied = await AuditAsync(AuditActions.AccessDenied);

        Assert.Multiple(async () =>
        {
            Assert.That(viaAcme.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "VM de Boréal par la fiche d'ACME");
            Assert.That((await ErrorAsync(viaAcme))?.Message, Does.Contain("n'appartient pas au client ACME Industrie"));
            Assert.That(viaBoreal.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "client hors périmètre");
            Assert.That(infra.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "pas d'opération par l'infrastructure");
            Assert.That(denied.Any(a => a.EntityId == "client:acme/5010" && !a.Success), Is.True, "refus tracé");
            Assert.That(denied.Any(a => a.EntityId == "client:boreal" && !a.Success), Is.True, "client hors périmètre visé : tracé aussi");
        });
    }

    [Test]
    public async Task Console_WhenSupportOpensAnAcmeVm_ShouldOpenWithoutArmingAndTraceTheClient()
    {
        var response = await _SupportAcme.PostAsync("/api/clients/acme/vms/5001/console", null);
        var ticket = await ReadAsync<ConsoleTicketDto>(response);
        var detail = await GetAsync<ClientDetailDto>(_SupportAcme, "/api/clients/acme");
        var history = await GetAsync<ClientHistoryDto>(_SupportAcme, "/api/clients/acme/history");
        var console = (await AuditAsync(AuditActions.Console)).Where(a => a.EntityId == "5001" && a.Success).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "Metz en production, sans armement : la console est dispensée");
            Assert.That(ticket.SessionId, Is.Not.Empty);
            Assert.That(ticket.Password, Is.Not.Empty);
            Assert.That(console, Has.Count.GreaterThanOrEqualTo(1));
            Assert.That(console.First().OperationNumber, Is.Not.Null.And.Not.Empty, "n° d'opération de la console");
            Assert.That(console.First().Details, Does.Contain("client=ACME Industrie (acme)"), "tracée avec le client");
            Assert.That(console.First().UserEmail, Does.Contain("support.acme"));
            Assert.That(detail.Vms.Where(v => v.VmId == 5001).Select(v => v.CanConsole), Is.EqualTo(new[] { true }), "la carte de la VM propose la console");
            Assert.That(history.Entries.Any(e => e.Title == "Console"), Is.True, "la console figure dans l'historique du client");
        });
    }

    [Test]
    public async Task Console_WhenTheVmIsNotInTheClientsScope_ShouldBeRefused()
    {
        // VM 5011 (Boréal database) and not 5010: identical refusals merge in the history, the one of the history test must stay alone.
        var otherClientVm = await _SupportAcme.PostAsync("/api/clients/acme/vms/5011/console", null);
        var otherClient = await _SupportAcme.PostAsync("/api/clients/boreal/vms/5011/console", null);
        var infra = await _SupportAcme.PostAsync($"/api/datacenters/{_Metz.Id}/guests/5001/console", null);
        var denied = await AuditAsync(AuditActions.AccessDenied);

        Assert.Multiple(async () =>
        {
            Assert.That(otherClientVm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "VM de Boréal par la fiche d'ACME");
            Assert.That((await ErrorAsync(otherClientVm))?.Message, Does.Contain("n'appartient pas au client ACME Industrie"));
            Assert.That(otherClient.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "client hors périmètre");
            Assert.That(infra.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "pas de console de l'infrastructure pour le support");
            Assert.That(denied.Any(a => a.EntityId == "client:acme/5011" && !a.Success), Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task Console_WhenTheFunctionIsMissingOrTheScopeIsOneVmOrTheVmIsStopped_ShouldFollowTheScope()
    {
        var viewer = await PersonAsync("lecteur3.acme", "Lia Lecteur", await ViewerRoleAsync(), ScopeType.Client, "acme");
        var viaViewer = await viewer.PostAsync("/api/clients/acme/vms/5001/console", null);
        var onItsVm = await _ConsultantVm.PostAsync("/api/clients/acme/vms/5001/console", null);
        var onAnotherVm = await _ConsultantVm.PostAsync("/api/clients/acme/vms/5000/console", null);
        var stopped = await _Operator.PostAsync("/api/clients/delta/vms/5032/console", null);

        Assert.Multiple(async () =>
        {
            Assert.That(viaViewer.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "« Accès aux VM » manquant");
            Assert.That(onItsVm.StatusCode, Is.EqualTo(HttpStatusCode.OK), "périmètre « Une VM » : la console de cette VM");
            Assert.That(onAnotherVm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "mais pas celle des autres VM du client");
            Assert.That(stopped.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "VM arrêtée : rien à voir");
            Assert.That((await ErrorAsync(stopped))?.Message, Does.Contain("delta-web-01 est arrêtée"));
        });
    }

    [Test]
    public async Task ConsolePasskey_WhenAClientVmIsSigned_ShouldOpenThatScreenAndCheckTheRightAgainAtTheAnswer()
    {
        const string door = "/api/clients/acme/vms/5001/console/passkey";
        var person = await PersonAsync("passkey.acme", "Paule Acme", Profiles.SupportClient, ScopeType.Client, "acme");
        var oid = new JsonWebToken(person.DefaultRequestHeaders.Authorization!.Parameter).Subject;
        await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, true);
        await ProductionPasskeyTestSetup.AddAsync(_Factory.Services, oid, "Y2xlLWFjbWU");
        try
        {
            async Task<HttpResponseMessage> AnswerAsync(string url)
            {
                var defi = await SendAsync<PasskeyChallengeDto>(person, HttpMethod.Post, door + "/challenge", null);
                return await person.PostAsJsonAsync(url, ProductionPasskeyTestSetup.Answer(defi, "Y2xlLWFjbWU"));
            }

            var unsigned = await person.PostAsync("/api/clients/acme/vms/5001/console", null);
            var otherVm = await person.PostAsync("/api/clients/acme/vms/5011/console/passkey/challenge", null);
            var otherVmAnswer = await AnswerAsync("/api/clients/acme/vms/5011/console/passkey");
            var signed = await AnswerAsync(door);
            var opened = await person.PostAsync("/api/clients/acme/vms/5001/console", null);
            var neighbour = await person.PostAsync("/api/clients/acme/vms/5000/console", null);
            var late = await SendAsync<PasskeyChallengeDto?>(person, HttpMethod.Post, "/api/clients/acme/vms/5000/console/passkey/challenge", null);
            var right = (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments")).Single(a => oid.EndsWith(a.PrincipalId, StringComparison.Ordinal));
            await _Admin.DeleteAsync($"/api/rights/assignments/{right.Id}");
            var withdrawn = await person.PostAsJsonAsync("/api/clients/acme/vms/5000/console/passkey", ProductionPasskeyTestSetup.Answer(late!, "Y2xlLWFjbWU"));

            Assert.Multiple(() =>
            {
                Assert.That(unsigned.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(otherVm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "VM hors du pool du client");
                Assert.That(otherVmAnswer.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "vérifié de nouveau à la réponse");
                Assert.That(signed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(opened.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(neighbour.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "autre VM du même client");
                Assert.That(withdrawn.IsSuccessStatusCode, Is.False, "droit retiré entre la demande et la réponse");
            });
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }

    [Test]
    public async Task ConsoleRelay_WhenSupportHasAccessToVmsOnly_ShouldLetItInAndKeepOutThoseWithoutAnyConsoleFunction()
    {
        var viewer = await PersonAsync("lecteur4.acme", "Lana Lecteur", await ViewerRoleAsync(), ScopeType.Client, "acme");

        // Not a WebSocket: the relay answers 400 to admitted people, 403 to the others (the single-use session does the rest).
        var support = await _SupportAcme.GetAsync("/api/console/inconnue");
        var reader = await viewer.GetAsync("/api/console/inconnue");

        Assert.Multiple(() =>
        {
            Assert.That(support.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "« Accès aux VM » ouvre le relais");
            Assert.That(reader.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Power_WhenSupportRebootsAnAcmeVm_ShouldRequireArmingThenRunAndBeAudited()
    {
        var locked = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/vms/5001/power", new ClientPowerRequest { Action = PowerAction.Reboot },
            ApiFactory.Json);
        var lockedError = await ErrorAsync(locked);
        var arming = await ArmClientAsync(_SupportAcme, "acme");
        // A task of a previous test on an ACME VM locks the client until it ends ("operator view" page).
        await WaitUnlockedAsync(_SupportAcme, "acme");
        var result = await SendAsync<OperationResult>(_SupportAcme, HttpMethod.Post, "/api/clients/acme/vms/5001/power",
            new ClientPowerRequest { Action = PowerAction.Reboot });
        var forced = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/vms/5001/power", new ClientPowerRequest { Action = PowerAction.Stop },
            ApiFactory.Json);
        var operations = await AuditAsync(AuditActions.ClientOperation);
        var history = await GetAsync<ClientHistoryDto>(_SupportAcme, "/api/clients/acme/history");
        await _SupportAcme.DeleteAsync("/api/clients/acme/arming");

        Assert.Multiple(() =>
        {
            Assert.That(locked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(lockedError?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "Metz en production : armement d'abord");
            Assert.That(arming.IsArmed, Is.True, "armé par la route du client");
            Assert.That(result.Upid, Does.StartWith("UPID:"));
            Assert.That(result.Task, Is.Not.Null, "tâche suivie dans le bandeau");
            Assert.That(forced.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "arrêt forcé non proposé sur la fiche client");
            Assert.That(operations.Any(a => a is { EntityId: "acme", Success: true } && a.Upid == result.Upid), Is.True, "opération au nom du client");
            Assert.That(operations.Any(a => a is { EntityId: "acme", Success: false }), Is.True, "l'échec (verrouillé) aussi");
            Assert.That(history.Entries.Count(e => e.Upid == result.Upid), Is.EqualTo(1), "une seule ligne pour la tâche");
            Assert.That(history.Entries.Single(e => e.Upid == result.Upid) is { Source: ClientHistorySource.Audit, Title: "Opération depuis la fiche" }, Is.True);
        });
    }

    [Test]
    public async Task ArmAsync_WhenPasskeyRequiredOnClientDatacenter_ShouldThrowForbidden()
    {
        // Under "Production arming by passkey", the client route no longer arms Metz (production) by the code.
        await SetPasskeyModeAsync(true);
        try
        {
            var url = "/api/clients/acme/arming";
            var challenge = await _SupportAcme.GetChallengeAsync(url);
            var (response, _) = await _SupportAcme.PostArmAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
            var status = await GetAsync<ArmingStatusDto>(_SupportAcme, url);

            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(status.IsArmed, Is.False, "le code n'arme pas la production du client");
            });
        }
        finally
        {
            await SetPasskeyModeAsync(false);
            await _SupportAcme.DeleteAsync("/api/clients/acme/arming");
        }
    }

    [Test]
    public async Task ArmingChallengeAsync_WhenPasskeyRequiredOnClientDatacenter_ShouldFlagPasskey()
    {
        // The challenge of the client route says "passkey", no longer a code that ArmAsync would then refuse.
        await SetPasskeyModeAsync(true);
        try
        {
            var challenge = await _SupportAcme.GetChallengeAsync("/api/clients/acme/arming");

            Assert.Multiple(() =>
            {
                Assert.That(challenge.Passkey, Is.True);
                Assert.That(challenge.Code, Is.Null.Or.Empty, "aucun code à recopier");
            });
        }
        finally
        {
            await SetPasskeyModeAsync(false);
        }
    }

    private Task SetPasskeyModeAsync(bool on) => ProductionPasskeyTestSetup.SetAsync(_Factory.Services, on);

    [Test]
    public async Task Arming_WhenCallerHasNoOperation_ShouldBeRefused()
    {
        var viewer = await PersonAsync("lecteur2.acme", "Lou Lecteur", await ViewerRoleAsync(), ScopeType.Client, "acme");

        var challenge = await viewer.PostAsync("/api/clients/acme/arming/challenge", null);
        var status = await GetAsync<ArmingStatusDto>(viewer, "/api/clients/acme/arming");

        Assert.Multiple(() =>
        {
            Assert.That(challenge.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(status.IsArmed, Is.False);
        });
    }

    [Test]
    public async Task History_WhenSemaphoreIsConfigured_ShouldMixAuditProxmoxAndSemaphore()
    {
        var history = await GetAsync<ClientHistoryDto>(_Admin, "/api/clients/acme/history");

        Assert.Multiple(() =>
        {
            Assert.That(history.Semaphore, Is.EqualTo(ClientConnectorState.Ok));
            Assert.That(history.ProxmoxError, Is.Null);
            Assert.That(history.Entries.Where(e => e.Source == ClientHistorySource.Semaphore).Select(e => e.Title), Does.Contain("Mettre à jour l'application"));
            Assert.That(history.Entries.Where(e => e.Source == ClientHistorySource.Audit).Select(e => e.Title), Does.Contain("Fiche importée"));
            Assert.That(history.Entries.Zip(history.Entries.Skip(1)).All(p => p.First.At >= p.Second.At), Is.True, "les plus récentes d'abord");
            Assert.That(history.Entries.Where(e => e.Source == ClientHistorySource.Semaphore).All(e => e.Hint!.StartsWith("tâche Semaphore", StringComparison.Ordinal)),
                Is.True, "n° de tâche au survol");
            Assert.That(history.Entries.Where(e => e.Source == ClientHistorySource.Semaphore).Select(e => e.Detail), Has.Some.StartWith("Réussie en"),
                "issue et durée en clair");
        });
    }

    // ------------------------------------------------------------------------------------------- Connectors not configured

    [Test]
    public async Task Detail_WhenConnectorsAreNotConfigured_ShouldAnswerWithoutError()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakeMetzAsync();
        using var admin = factory.CreateClient();
        // Named as the clients' datacenter ("Client datacenters" setting, Metz by default).
        var metz = await SendAsync<DatacenterDto>(admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));

        var imported = await SendAsync<ClientImportResultDto>(admin, HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = metz.Id });
        var accueil = await GetAsync<AccueilClientsDto>(admin, "/api/clients/accueil");
        var detail = await GetAsync<ClientDetailDto>(admin, "/api/clients/citadel");
        var guacamole = await GetAsync<ClientGuacamoleDto>(admin, "/api/clients/citadel/guacamole");
        var monitors = await GetAsync<ClientMonitorsDto>(admin, "/api/clients/citadel/monitors");
        var history = await GetAsync<ClientHistoryDto>(admin, "/api/clients/citadel/history");

        Assert.Multiple(() =>
        {
            Assert.That(imported.Created, Has.Count.EqualTo(FakePveState.MetzClients.Length), "import Proxmox seul");
            Assert.That(imported.Created.All(c => c.SemaphoreEnvironmentId is null), Is.True);
            Assert.That(accueil is { SemaphoreConfigured: false, UptimeConfigured: false, Notes.Count: 0 }, Is.True);
            Assert.That(accueil.Clients.Single(c => c.Code == "citadel") is { Uptime: null, LastUpdate: null, Alerts.Count: 0 }, Is.True,
                "sans Uptime Kuma, pas d'alerte de sonde");
            Assert.That(detail.Vms, Has.Count.EqualTo(2));
            Assert.That(guacamole.State, Is.EqualTo(ClientConnectorState.NotConfigured));
            Assert.That(monitors.State, Is.EqualTo(ClientConnectorState.NotConfigured));
            Assert.That(history.Semaphore, Is.EqualTo(ClientConnectorState.NotConfigured));
            Assert.That(history.Entries, Is.Not.Empty, "audit et tâches Proxmox restent");
        });
    }

    // ------------------------------------------------------------------------------------------- Fixes after review

    [Test]
    public async Task Registry_WhenOperatorTargetsAnInfrastructureDatacenterOrTheLaboPool_ShouldBeRefused()
    {
        // Same fake Proxmox (same pools), but a datacenter that is not listed in "Client datacenters" (Metz by default).
        var infra = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Infra Paris"));
        var acme = (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "acme");

        var created = await _Operator.PostAsJsonAsync("/api/clients-registry", new ClientUpsertRequest
        {
            Code = "intrus", Name = "Intrus", DatacenterId = infra.Id, Pool = "acme"
        }, ApiFactory.Json);
        var repointed = await _Operator.PutAsJsonAsync("/api/clients-registry/acme", Upsert(acme) with { DatacenterId = infra.Id }, ApiFactory.Json);
        var preview = await _Operator.GetAsync($"/api/clients-registry/import/{infra.Id}");
        var labo = await _Operator.PostAsJsonAsync("/api/clients-registry", new ClientUpsertRequest
        {
            Code = "labo-client", Name = "Labo déguisé", DatacenterId = _Metz.Id, Pool = "labo"
        }, ApiFactory.Json);
        var laboRepointed = await _Operator.PutAsJsonAsync("/api/clients-registry/acme", Upsert(acme) with { Pool = "labo" }, ApiFactory.Json);
        var choices = await GetAsync<IReadOnlyList<DatacenterRef>>(_Operator, "/api/clients-registry/datacenters");
        var after = (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "acme");

        Assert.Multiple(async () =>
        {
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "création sur un datacenter d'infrastructure");
            Assert.That((await ErrorAsync(created))?.Message, Does.Contain("Infra Paris ne porte pas de clients"));
            Assert.That(repointed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "fiche re-pointée vers l'infrastructure");
            Assert.That(preview.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "aperçu de l'import");
            Assert.That(labo.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "pool du labo à la création");
            Assert.That((await ErrorAsync(labo))?.Message, Does.Contain("celui du labo"));
            Assert.That(laboRepointed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "pool du labo en modification");
            Assert.That(choices.Select(d => d.Name), Is.EqualTo(new[] { "Metz" }), "seuls les datacenters des clients sont proposés");
            Assert.That(after.DatacenterId == _Metz.Id && after.Pool == "acme", Is.True, "fiche inchangée");
        });
    }

    [Test]
    public async Task Power_WhenClientDatacenterIsNoLongerAClientDatacenter_ShouldBeRefusedAndAudited()
    {
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, $"/api/settings/{ClientsSettings.Datacenters.Key}", new SettingUpdateRequest { Value = "Autre" });
        try
        {
            var power = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/vms/5001/power", new ClientPowerRequest { Action = PowerAction.Reboot },
                ApiFactory.Json);
            var challenge = await _SupportAcme.PostAsync("/api/clients/acme/arming/challenge", null);
            var detail = await GetAsync<ClientDetailDto>(_SupportAcme, "/api/clients/acme");
            var denied = await AuditAsync(AuditActions.AccessDenied);

            Assert.Multiple(async () =>
            {
                Assert.That(power.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ErrorAsync(power))?.Message, Does.Contain("Metz ne porte pas de clients"));
                Assert.That(challenge.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "pas d'armement par la fiche non plus");
                Assert.That(detail.CanOperate, Is.False, "fiche lisible, gestes retirés");
                Assert.That(denied.Any(a => a.EntityId == "client:acme/5001" && a.Details!.Contains("ne porte pas de clients", StringComparison.Ordinal)), Is.True,
                    "refus tracé");
            });
        }
        finally
        {
            await SendAsync<SettingDto>(_Admin, HttpMethod.Put, $"/api/settings/{ClientsSettings.Datacenters.Key}", new SettingUpdateRequest { Value = "Metz" });
        }
    }

    [Test]
    public async Task Arming_WhenVmScopeTargetsAnotherClient_ShouldAnswerNotFound()
    {
        var status = await _ConsultantVm.GetAsync("/api/clients/boreal/arming");
        var disarm = await _ConsultantVm.DeleteAsync("/api/clients/boreal/arming");
        var palette = await GetAsync<IReadOnlyList<ClientChoiceDto>>(_ConsultantVm, "/api/clients");
        var disarms = await AuditAsync(AuditActions.Disarm);
        // Environment (API and MCP) and task of a client outside the scope: same answer as for a made-up code (no existence oracle).
        var limited = await PersonAsync("t15.vm", "Tess Vm", Profiles.SupportClient, ScopeType.Vm, $"{_Metz.Id}/5001", Profiles.LectureInfra);
        async Task<(HttpStatusCode, string)> Answer(string url, string code)
        {
            using var response = await limited.GetAsync(string.Format(CultureInfo.InvariantCulture, url, code));
            // Only the request traceId differs.
            var body = (await response.Content.ReadAsStringAsync()).Replace(code, "<code>", StringComparison.Ordinal);
            return (response.StatusCode, body[..Math.Max(0, body.IndexOf("\"traceId\"", StringComparison.Ordinal))]);
        }

        var own = await limited.GetAsync("/api/clients/acme/environment");
        var environment = (Foreign: await Answer("/api/clients/{0}/environment", "boreal"), Unknown: await Answer("/api/clients/{0}/environment", "zz-nope"));
        var run = (Foreign: await Answer("/api/clients/{0}/runs/1", "boreal"), Unknown: await Answer("/api/clients/{0}/runs/1", "zz-nope"));
        var created = await limited.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "t15", Scope = global::Entities.Services.ApiTokenScopes.ReadAll });
        var token = (await ReadAsync<ApiTokenCreatedDto>(created)).Token;
        var http = _Factory.CreateClient();
        await using var mcp = await ModelContextProtocol.Client.McpClient.CreateAsync(new ModelContextProtocol.Client.HttpClientTransport(
            new ModelContextProtocol.Client.HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
            }, http, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, ownsHttpClient: true));
        async Task<string> Tool(string code) => string.Concat((await mcp.CallToolAsync("get_client_environment", new Dictionary<string, object?> { ["code"] = code }))
            .Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text)).Replace(code, "<code>", StringComparison.Ordinal);
        var tool = (Foreign: await Tool("boreal"), Unknown: await Tool("zz-nope"));
        var ownTool = await Tool("acme");
        var whole = await _SupportAcme.GetAsync("/api/clients/acme/environment");

        Assert.Multiple(() =>
        {
            Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "vue partielle : l'environnement montrerait les VM qu'elle ne voit pas");
            Assert.That(ownTool, Does.Contain("certaines VM"), "MCP get_client_environment : même refus en vue partielle");
            Assert.That(whole.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "vue entière du client : son environnement");
            Assert.That(environment.Foreign.Item1, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(environment.Foreign, Is.EqualTo(environment.Unknown), "environnement : même statut, même corps");
            Assert.That(run.Foreign.Item1, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(run.Foreign, Is.EqualTo(run.Unknown), "tâche : « client introuvable », pas « tâche introuvable »");
            Assert.That(tool.Foreign, Does.Contain("introuvable").And.EqualTo(tool.Unknown), "MCP get_client_environment : même refus");
            Assert.That(status.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "comme la fiche : un autre client n'existe pas pour elle");
            Assert.That(disarm.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(disarms.Any(a => a.Details!.Contains("Boréal", StringComparison.Ordinal)), Is.False, "aucun désarmement au nom de Boréal");
            Assert.That(palette.Select(c => c.Code), Is.EqualTo(new[] { "acme" }), "palette : le client de sa VM seulement");
        });
    }

    [Test]
    public async Task History_WhenOnlyOneVmIsSeen_ShouldHideTheOtherVmsOperationsRefusalsAndSemaphore()
    {
        var refused = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/vms/5010/power", new ClientPowerRequest { Action = PowerAction.Reboot },
            ApiFactory.Json);
        await ArmClientAsync(_SupportAcme, "acme");
        await WaitUnlockedAsync(_SupportAcme, "acme");
        var other = await SendAsync<OperationResult>(_SupportAcme, HttpMethod.Post, "/api/clients/acme/vms/5000/power",
            new ClientPowerRequest { Action = PowerAction.Reboot });
        await _SupportAcme.DeleteAsync("/api/clients/acme/arming");

        var partial = await GetAsync<ClientHistoryDto>(_ConsultantVm, "/api/clients/acme/history");
        var full = await GetAsync<ClientHistoryDto>(_SupportAcme, "/api/clients/acme/history");
        var monitors = await GetAsync<ClientMonitorsDto>(_ConsultantVm, "/api/clients/acme/monitors");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(partial.Entries.Any(e => e.Upid == other.Upid), Is.False, "opération sur la VM 5000, hors de sa vue");
            Assert.That(partial.Entries.Any(e => e.VmId is { } vm && vm != 5001), Is.False, "rien d'une autre VM");
            Assert.That(partial.Entries.Any(e => e.Source == ClientHistorySource.Semaphore), Is.False, "tâches Semaphore du client entier");
            Assert.That(partial.Entries.Any(e => e.Title == "Fiche importée"), Is.True, "les lignes de la fiche restent");
            Assert.That(full.Entries.Any(e => e.Upid == other.Upid), Is.True);
            Assert.That(full.Entries.Any(e => e is { Title: "Accès refusé", VmId: 5010, Success: false }), Is.True, "refus sur le client, dans son historique");
            Assert.That(monitors.Monitors, Is.Empty, "sondes du client entier (« acme · app »), pas de sa VM");
        });
    }

    /// <summary>
    ///     VM number reused by Proxmox. The history only keeps, for a VM, the audit after its creation (meta ctime):
    ///     not the old VM with the same number, but the VM renamed since; a VM without a date keeps everything.
    /// </summary>
    [Test]
    public async Task History_WhenAVmIdWasReused_ShouldKeepOnlyTheAuditSinceTheVmWasCreated()
    {
        var now = DateTimeOffset.UtcNow;
        var vm = _Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && r["vmid"] is 5000);
        var config = _Factory.FakePveState.Guest((string)vm["node"]!, "qemu", 5000).Config;
        config.TryGetValue("meta", out var meta);
        config["meta"] = $"creation-qemu=9.0.2,ctime={now.AddMinutes(-20).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        try
        {
            await using (var scope = _Factory.Services.CreateAsyncScope())
            {
                var audit = scope.ServiceProvider.GetRequiredService<IAuditRepository>();
                await audit.InsertAsync(VmLine("5000", "acme-ancienne-01", now.AddMinutes(-30)), CancellationToken.None);
                await audit.InsertAsync(VmLine("5000", "acme-avant-renommage", now.AddMinutes(-10)), CancellationToken.None);
                await audit.InsertAsync(VmLine("5001", "acme-sans-date", now.AddMinutes(-30)), CancellationToken.None);
            }

            var history = await GetAsync<ClientHistoryDto>(_SupportAcme, "/api/clients/acme/history");
            var details = history.Entries.Where(e => e.Source == ClientHistorySource.Audit).Select(e => e.Detail).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(details, Does.Not.Contain("acme-ancienne-01"), "ancienne VM au même n°, avant la création");
                Assert.That(details, Does.Contain("acme-avant-renommage"), "un renommage ne perd rien");
                Assert.That(details, Does.Contain("acme-sans-date"), "date de création inconnue : tout reste");
            });
        }
        finally
        {
            if (meta is null)
                config.Remove("meta");
            else
                config["meta"] = meta;
        }
    }

    private AuditRecord VmLine(string vmId, string name, DateTimeOffset at) => new()
    {
        Timestamp = at, UserId = "user:am", UserEmail = "am@example.com", Action = AuditActions.Reboot, EntityType = AuditEntityTypes.VirtualMachine,
        EntityId = vmId, EntityName = name, DatacenterId = _Metz.Id, DatacenterName = _Metz.Name, Success = true
    };

    [Test]
    public async Task SemaphoreEnvironments_WhenRegistryReadsThem_ShouldNotReturnTheirVariables()
    {
        using var response = await _Operator.GetAsync("/api/clients-registry/semaphore-environments");
        var json = await response.Content.ReadAsStringAsync();
        var choices = await GetAsync<ClientSemaphoreChoicesDto>(_Operator, "/api/clients-registry/semaphore-environments");

        Assert.Multiple(() =>
        {
            Assert.That(choices.Environments.Select(e => e.Name), Does.Contain("acme"));
            Assert.That(json, Does.Not.Contain("extraVars").IgnoreCase, "identifiant et nom seulement");
            Assert.That(json, Does.Not.Contain("app_version"));
        });
    }

    [Test]
    public async Task Update_WhenFicheChangedSinceItWasRead_ShouldRefuseAndToggleShouldKeepTheOtherFields()
    {
        var read = (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "fjord");
        var first = await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/fjord",
            Upsert(read) with { Contact = "Ingrid Fjord", Version = read.Version });
        var stale = await _Admin.PutAsJsonAsync("/api/clients-registry/fjord", Upsert(read) with { Notes = "écrase ?", Version = read.Version }, ApiFactory.Json);
        var deactivated = await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord/active", new ClientActiveRequest { Active = false });
        var reactivated = await SendAsync<ClientDto>(_Admin, HttpMethod.Put, "/api/clients-registry/fjord/active", new ClientActiveRequest { Active = true });
        var audit = await AuditAsync(AuditActions.ClientDeactivate);

        Assert.Multiple(async () =>
        {
            Assert.That(first.Version, Is.Not.EqualTo(read.Version), "nouvelle version à chaque enregistrement");
            Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "version lue dépassée : refusé, pas écrasé");
            Assert.That((await ErrorAsync(stale))?.Message, Does.Contain("modifiée entre-temps"));
            Assert.That(deactivated is { Active: false, Contact: "Ingrid Fjord", Notes: null }, Is.True, "seul « actif » change");
            Assert.That(reactivated is { Active: true, Contact: "Ingrid Fjord" }, Is.True);
            Assert.That(audit.Any(a => a.EntityId == "fjord"), Is.True, "désactivation tracée");
        });
    }

    [Test]
    public async Task Detail_WhenBackupsCannotBeRead_ShouldSayTheyAreUnknownRatherThanMissing()
    {
        // A datacenter never read (no backup cached), on the same fake Proxmox.
        var other = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Metz Sauvegardes") with { ApiUrl = "http://metz-sauvegardes.test:8006" });
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.Clients.Add(new ClientRow { Code = "fjord-bis", Name = "Fjord bis", DatacenterId = other.Id, Pool = "fjord", CreatedBy = "test" });
            await db.SaveChangesAsync();
        }

        // Inventory read (cached for a few seconds), then the datacenter no longer answers: only the backups, read afterwards, fail.
        await using (var scope = _Factory.Services.CreateAsyncScope())
        {
            var record = await scope.ServiceProvider.GetRequiredService<IDatacenterRepository>().GetAsync(other.Id, CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<Wilco.Api.Services.IInventoryService>().GetNodesAsync(record!, CancellationToken.None);
        }

        _Factory.Network.Kill("metz-sauvegardes.test");
        try
        {
            var detail = await GetAsync<ClientDetailDto>(_Admin, "/api/clients/fjord-bis");

            Assert.Multiple(() =>
            {
                Assert.That(detail.BackupsKnown, Is.False, "les onglets VM et Sauvegardes disent « inconnue », ni « aucune » ni « à jour »");
                Assert.That(detail.Vms, Is.Not.Empty);
                Assert.That(detail.Vms.All(v => v.LastBackup is null), Is.True);
                Assert.That(detail.Alerts.Any(a => a.Kind is ClientAlertKind.BackupMissing or ClientAlertKind.BackupOld), Is.False,
                    "rien ne dit qu'elles manquent (fjord-db-01 n'a pourtant aucune sauvegarde)");
                Assert.That(detail.Error, Does.Contain("Sauvegardes de Metz Sauvegardes illisibles"));
            });
        }
        finally
        {
            _Factory.Network.Revive("metz-sauvegardes.test");
            await using var db = await Contexts().CreateDbContextAsync();
            db.Clients.Remove(await db.Clients.SingleAsync(c => c.Code == "fjord-bis"));
            await db.SaveChangesAsync();
        }
    }

    [Test]
    public async Task Wilco_WhenDatacenterIsDownAndOnlyAVmIsGiven_ShouldSayItRatherThanNotFound()
    {
        var dead = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Metz Secours") with { ApiUrl = "http://metz-secours.test:8006" });
        _Factory.Network.Kill("metz-secours.test");
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.Clients.Add(new ClientRow { Code = "gamma", Name = "Gamma Conseil", DatacenterId = dead.Id, Pool = "gamma", CreatedBy = "test" });
            await db.SaveChangesAsync();
        }

        try
        {
            var consultant = await PersonAsync("conso.gamma", "Gaël Gamma", Profiles.SupportClient, ScopeType.Vm, $"{dead.Id}/2001");
            var detail = await consultant.GetAsync("/api/clients/gamma");
            var accueil = await GetAsync<AccueilClientsDto>(consultant, "/api/clients/accueil");
            var admin = await GetAsync<AccueilClientsDto>(_Admin, "/api/clients/accueil");

            Assert.Multiple(async () =>
            {
                Assert.That(detail.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "ni « Client introuvable », ni la fiche");
                Assert.That((await ErrorAsync(detail))?.Message, Does.Contain("Metz Secours ne répond pas"));
                Assert.That(accueil.Clients, Is.Empty, "pas montré : rien ne dit que sa VM est dans ce pool");
                Assert.That(accueil.Notes, Has.Some.Contains("Metz Secours ne répond pas : les clients que vous voyez par une de leurs VM"));
                Assert.That(admin.Clients.Single(c => c.Code == "gamma").Error, Does.Contain("Metz Secours"), "client entier : montré avec l'erreur");
            });
        }
        finally
        {
            await using var db = await Contexts().CreateDbContextAsync();
            _Factory.Network.Revive("metz-secours.test");
            db.Clients.Remove(await db.Clients.SingleAsync(c => c.Code == "gamma"));
            await db.SaveChangesAsync();
        }
    }

    // ------------------------------------------------------------------------------------------- Outils

    private static ClientUpsertRequest Upsert(ClientDto client) => new()
    {
        Code = client.Code, Name = client.Name, DatacenterId = client.DatacenterId, Pool = client.Pool, SemaphoreProjectId = client.SemaphoreProjectId,
        SemaphoreEnvironmentId = client.SemaphoreEnvironmentId, GuacamoleGroup = client.GuacamoleGroup, UptimeFilter = client.UptimeFilter,
        AppVersion = client.AppVersion, Contact = client.Contact, Notes = client.Notes, Active = client.Active
    };

    /// <summary>Custom role "Lecture clients": "See the clients" only.</summary>
    private async Task<string> ViewerRoleAsync()
    {
        var roles = await GetAsync<IReadOnlyList<RoleDto>>(_Admin, "/api/rights/roles");
        if (roles.FirstOrDefault(r => r.Name == "Lecture clients") is { } existing)
            return existing.Id;
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Lecture clients", Description = "Voir les clients", Functions = [Capabilities.ClientsView] });
        return role.Id;
    }

    /// <summary>Waits for the end of the current operation on the client (Proxmox task of a previous test): otherwise an action is refused (409).</summary>
    private static async Task WaitUnlockedAsync(HttpClient client, string code)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if ((await GetAsync<ClientLockStateDto>(client, $"/api/clients/{code}/lock")).Lock is null)
                return;
            await Task.Delay(200);
        }

        Assert.Fail($"{code} toujours verrouillé");
    }

    private static async Task<ArmingStatusDto> ArmClientAsync(HttpClient client, string code)
    {
        var url = $"/api/clients/{code}/arming";
        var challenge = await client.GetChallengeAsync(url);
        var (_, body) = await client.PostArmAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action)
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { Action = action, PageSize = 500 }, CancellationToken.None);
        return page.Items;
    }

    private IDbContextFactory<WilcoDbContext> Contexts() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task SaveIntegrationAsync(IntegrationType type, IntegrationUpsertRequest request) =>
        await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{type}", request);

    /// <summary>Local account that replaced its temporary password, with a role on a scope.</summary>
    private async Task<HttpClient> PersonAsync(string login, string name, string role, ScopeType scope, string? scopeId, params string[] moreRoles)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = name, Email = login + "@example.com" });
        foreach (var profile in moreRoles.Prepend(role))
        {
            await _Factory.GrantAsync(_Admin, new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = profile, ScopeType = scope, ScopeId = scopeId
            });
        }

        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} : {body.Error?.Message}");
        return body.Data!;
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
        var client = _Factory.CreateClient();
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
}
