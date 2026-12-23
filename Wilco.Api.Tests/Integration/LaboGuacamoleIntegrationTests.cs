using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.FakePve;
using LaboCatalog = Entities.Settings.LaboSettings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Lab RDP in the browser, end to end against the fake Proxmox and the fake in-memory Guacamole: connection created in the
///     Lab group with the address and password of the VM, read access for the owner only, update when the address changes, refusals
///     (admin, other person, VM off, Guacamole not configured, option turned off, "view as", unknown Guacamole account) all audited, and
///     connection removed when the environment is deleted, even with Guacamole down.
/// </summary>
[TestFixture]
public sealed class LaboGuacamoleIntegrationTests
{
    private const string Owner = "tester@example.com";
    private const string GuacamolePassword = "mot de passe Guacamole du labo";
    private const string ServicesUrl = "http://fake-services.test";
    private const string GuacamolePublicUrl = "https://guacamole.example.com/guacamole";

    /// <summary>Encryption key shared by the APIs that share the database (secrets of datacenters and Guacamole readable by all).</summary>
    private static readonly string _MasterKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private WebApplication _Services = null!;
    private FakeGuacamoleState _Guacamole = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private LaboModelDto _Model = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1, GuacamoleUser = "wilco", GuacamolePassword = GuacamolePassword },
            configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Guacamole = _Services.Services.GetRequiredService<FakeGuacamoleState>();
        _Guacamole.AddUser(Owner);

        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Encryption:MasterKey"] = _MasterKey }) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await SendAsync<SettingDto>(HttpMethod.Put, "/api/settings/" + LaboCatalog.StabilizationSeconds.Key, new SettingUpdateRequest { Value = "0" });
        await SaveGuacamoleAsync(GuacamoleSettings());
        await SaveLaboAsync(enabled: true);
        await SendAsync<LaboTemplateDto>(HttpMethod.Post, "/api/labo/admin/templates", new LaboTemplateRequest { VmId = 9002 });
        _Model = await SendAsync<LaboModelDto>(HttpMethod.Post, "/api/labo/admin/models", new LaboModelRequest
        {
            Name = "Serveur seul", Description = "Un serveur d'application", Vms = [new LaboModelVm { TemplateVmId = 9002, Role = "Serveur d'application" }]
        });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Settings_ShouldListTheGuacamoleGroupsAndRefuseAGroupThatDoesNotExist()
    {
        var groups = await GetAsync<IReadOnlyList<GuacamoleGroupDto>>("/api/labo/admin/guacamole-groups");
        var settings = await GetAsync<LaboSettingsDto>("/api/labo/admin/settings");
        var unknown = await _Client.PutAsJsonAsync("/api/labo/admin/settings", settings with { GuacamoleGroup = "404" }, ApiFactory.Json);
        var error = (await unknown.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!.Error!;

        Assert.Multiple(() =>
        {
            Assert.That(groups.Select(g => g.Path), Does.Contain("Labo").And.Contain("Clients › ACME Industrie"));
            Assert.That(settings is { GuacamoleEnabled: true }, Is.True);
            Assert.That(settings.GuacamoleGroup, Is.EqualTo(_Guacamole.LaboGroupId));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(error.Message, Does.Contain("n° 404").And.Contain("introuvable"));
        });
    }

    [Test]
    public async Task Open_WhenTheOwnerAsks_ShouldWriteTheConnectionWithTheVmAddressAndPasswordForHimOnlyThenFollowTheAddress()
    {
        var env = await CreateAsync("rdp-web");
        var vm = env.Vms.Single();
        var credentials = await GetAsync<LaboCredentialsDto>($"/api/labo/environments/{env.Id}/vms/{vm.VmId}/credentials");

        using var first = await PostOpenAsync(env.Id, vm.VmId);
        var raw = await first.Content.ReadAsStringAsync();
        var link = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<LaboGuacamoleLinkDto>>(raw, ApiFactory.Json)!.Data!;
        var id = _Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Single(c => c.Value == link.ConnectionName).Key;
        var parameters = _Guacamole.ConnectionParameters(id)!;
        var logins = _Guacamole.Logins;
        var again = await OpenAsync(env.Id, vm.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(link.Url, Does.StartWith(GuacamolePublicUrl + "/#/client/"), "adresse pour le navigateur, sans jeton");
            Assert.That(link.Account, Is.EqualTo(Owner));
            Assert.That(link.ConnectionName, Is.EqualTo($"{vm.Name} (rdp-web, {env.Id[..6]})"));
            Assert.That(parameters["hostname"], Is.EqualTo(vm.Ip), "la connexion porte l'adresse de la VM");
            Assert.That(parameters["port"], Is.EqualTo("3389"));
            Assert.That(parameters["username"], Is.EqualTo(@".\Administrateur"));
            Assert.That(parameters["password"], Is.EqualTo(credentials.Password), "mot de passe de la VM déjà rempli");
            Assert.That(parameters["ignore-cert"], Is.EqualTo("true"));
            Assert.That(raw, Does.Not.Contain(credentials.Password), "jamais le mot de passe dans la réponse");
            Assert.That(_Guacamole.ReadableBy(Owner), Does.Contain(id), "lecture au propriétaire");
            Assert.That(again.Url, Is.EqualTo(link.Url), "même connexion, rien à réécrire");
            Assert.That(_Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Count(c => c.Value == link.ConnectionName), Is.EqualTo(1));
            Assert.That(_Guacamole.Logins, Is.EqualTo(logins), "jeton du compte de service réutilisé");
        });

        // The VM address has changed since the last opening (here, the stored address): the connection is updated, not recreated.
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.LaboVms.Where(v => v.EnvironmentId == env.Id).ExecuteUpdateAsync(set => set.SetProperty(v => v.GuacamoleHost, "10.99.99.99"));
        await OpenAsync(env.Id, vm.VmId);
        var afterMove = _Guacamole.ConnectionParameters(id)!["hostname"];

        // Connection deleted by hand in Guacamole: a new one is created.
        await DeleteInGuacamoleAsync(id);
        var recreated = await OpenAsync(env.Id, vm.VmId);
        var newId = _Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Single(c => c.Value == link.ConnectionName).Key;

        var audit = await AuditAsync();
        var mine = audit.Where(e => e.EntityId == vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture) && e.Success).Select(e => e.Details!).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(afterMove, Is.EqualTo(vm.Ip));
            Assert.That(newId, Is.Not.EqualTo(id));
            Assert.That(recreated.Url, Is.Not.EqualTo(link.Url));
            Assert.That(_Guacamole.ReadableBy(Owner), Does.Contain(newId));
            Assert.That(new[] { " créée vers ", " inchangée vers ", " mise à jour vers " }.Where(done => !mine.Any(d => d.Contains(done, StringComparison.Ordinal))),
                Is.Empty, "création, ouverture sans écriture et mise à jour audités");
            Assert.That(audit.Any(e => (e.Details ?? "").Contains(credentials.Password, StringComparison.Ordinal)), Is.False, "jamais le mot de passe dans l'audit");
        });

        // Deleting the environment removes its connection.
        await DeleteAsync(env.Id);
        var cleanup = (await AuditAsync()).FirstOrDefault(e => e.EntityId == env.Id && e.Details!.StartsWith("connexion(s) Guacamole retirée(s)", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(_Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Keys, Has.None.EqualTo(newId), "connexion retirée de Guacamole");
            Assert.That(_Guacamole.ReadableBy(Owner), Has.None.EqualTo(newId));
            Assert.That(cleanup?.Success, Is.True, "retrait audité");
        });
    }

    [Test]
    public async Task Open_WhenAnAdminOrAnotherPersonAsks_ShouldRefuseAndAudit()
    {
        var env = await CreateAsync("rdp-prive");
        var vm = env.Vms.Single();
        var before = _Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Count;
        // "Use the Lab" given on the Lab to one person: they see the environment of others (Lab per datacenter), without opening it.
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.User, PrincipalId = DevAuthenticationHandler.PrincipalId("voisin@example.com"), Profile = Profiles.Developpeur,
                ScopeType = ScopeType.Labo, CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // A Lab administrator (operates the environment), a person who sees it without owning it, and one who only has the role
        // with no right on its datacenter, on the same database.
        await using var admin = SameBase("admin@example.com", UserRoles.DevOps);
        await using var neighbour = SameBase("voisin@example.com", UserRoles.WilcoLabo);
        await using var stranger = SameBase("autre@example.com", UserRoles.WilcoLabo);
        // Each with its own fake Proxmox (its background processing reads the datacenters): the refusal comes before any reading of the VM.
        await admin.InitializeFakePveAsync();
        await neighbour.InitializeFakePveAsync();
        await stranger.InitializeFakePveAsync();
        using var adminClient = admin.CreateClient();
        using var neighbourClient = neighbour.CreateClient();
        using var strangerClient = stranger.CreateClient();
        var url = $"/api/labo/environments/{env.Id}/vms/{vm.VmId}/guacamole";
        var byAdmin = await adminClient.PostAsJsonAsync(url, new { });
        var byNeighbour = await neighbourClient.PostAsJsonAsync(url, new { });
        var byStranger = await strangerClient.PostAsJsonAsync(url, new { });
        var adminError = (await byAdmin.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!.Error!;
        var neighbourError = (await byNeighbour.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!.Error!;

        var refusals = (await AuditAsync()).Where(e => e is { Success: false } && e.EntityId == vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Select(e => e.UserEmail).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(byAdmin.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "un admin n'ouvre pas les sessions des autres");
            Assert.That(adminError.Message, Does.Contain("Seul son propriétaire"));
            Assert.That(byNeighbour.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "qui voit l'environnement sans en être le propriétaire : refus nommant son propriétaire");
            Assert.That(neighbourError.Message, Does.Contain("appartient à tester@example.com"));
            Assert.That(byStranger.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "sans droit sur son datacenter : introuvable (labo par datacenter)");
            Assert.That(refusals, Is.SupersetOf(new[] { "admin@example.com", "voisin@example.com", "autre@example.com" }), "refus audités");
            Assert.That(_Guacamole.ConnectionsIn(_Guacamole.LaboGroupId), Has.Count.EqualTo(before), "rien d'écrit dans Guacamole");
        });
        await DeleteAsync(env.Id);
    }

    private ApiFactory SameBase(string user, string roles) => new(roles: roles, settings: new Dictionary<string, string>
    {
        ["ConnectionStrings:Wilco"] = _Factory.ConnectionString, ["Encryption:MasterKey"] = _MasterKey, ["Authentication:DevUser"] = user
    });

    [Test]
    public async Task Open_WhenTheVmIsOffOrGuacamoleIsNotSetOrTheOptionIsOffOrViewingAs_ShouldRefuseClearly()
    {
        var env = await CreateAsync("rdp-refus");
        var vm = env.Vms.Single();

        // "View as": read-only, refusal by the guard.
        using var viewAs = new HttpRequestMessage(HttpMethod.Post, $"/api/labo/environments/{env.Id}/vms/{vm.VmId}/guacamole") { Content = JsonContent.Create(new { }) };
        viewAs.Headers.Add("X-Wilco-View-As", "user:quelquun");
        using var viewAsResponse = await _Client.SendAsync(viewAs);

        // Option turned off in the Lab settings.
        await SaveLaboAsync(enabled: false);
        var disabled = await ErrorAsync(await PostOpenAsync(env.Id, vm.VmId));
        await SaveLaboAsync(enabled: true);

        // Guacamole connector disabled (Integrations page).
        await SaveGuacamoleAsync(GuacamoleSettings() with { Enabled = false });
        var notConfigured = await ErrorAsync(await PostOpenAsync(env.Id, vm.VmId));
        await SaveGuacamoleAsync(GuacamoleSettings());

        // VM off.
        await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, $"/api/labo/environments/{env.Id}/power", new LaboPowerRequest { Action = LaboPowerAction.Stop });
        await WaitStatusAsync(env.Id, "stopped");
        var off = await ErrorAsync(await PostOpenAsync(env.Id, vm.VmId));

        Assert.Multiple(() =>
        {
            Assert.That(viewAsResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(disabled is { Status: HttpStatusCode.Conflict, Error.Code: ApiErrorCodes.InvalidState }, Is.True);
            Assert.That(disabled.Error.Message, Does.Contain("n'est pas activé pour le labo"));
            Assert.That(notConfigured is { Status: HttpStatusCode.Conflict, Error.Code: ApiErrorCodes.ConnectorNotConfigured }, Is.True);
            Assert.That(off is { Status: HttpStatusCode.Conflict, Error.Code: ApiErrorCodes.InvalidState }, Is.True);
            Assert.That(off.Error.Message, Does.StartWith("VM éteinte"));
        });
        await DeleteAsync(env.Id);
    }

    [Test]
    public async Task Open_WhenTheGuacamoleAccountIsUnknown_ShouldSayWhatToDoAndReuseTheConnectionOnceTheRuleIsFixed()
    {
        var env = await CreateAsync("rdp-compte");
        var vm = env.Vms.Single();

        // "identifiant" rule: "tester", unknown to the fake Guacamole.
        await SendAsync<SettingDto>(HttpMethod.Put, "/api/settings/" + LaboCatalog.GuacamoleAccount.Key, new SettingUpdateRequest { Value = LaboCatalog.GuacamoleAccountLogin });
        ErrorResult unknown;
        try
        {
            unknown = await ErrorAsync(await PostOpenAsync(env.Id, vm.VmId));
        }
        finally
        {
            await SendAsync<SettingDto>(HttpMethod.Put, "/api/settings/" + LaboCatalog.GuacamoleAccount.Key,
                new SettingUpdateRequest { Value = LaboCatalog.GuacamoleAccountEmail });
        }

        var created = _Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Where(c => c.Value.StartsWith(vm.Name, StringComparison.Ordinal)).ToList();
        var link = await OpenAsync(env.Id, vm.VmId);
        Assert.Multiple(() =>
        {
            Assert.That(unknown is { Status: HttpStatusCode.Conflict, Error.Code: ApiErrorCodes.InvalidState }, Is.True);
            Assert.That(unknown.Error.Message, Does.Contain("« tester »").And.Contain("introuvable"));
            Assert.That(created, Has.Count.EqualTo(1), "connexion créée et gardée malgré le refus");
            Assert.That(_Guacamole.ReadableBy("tester"), Is.Empty);
            Assert.That(link.Account, Is.EqualTo(Owner));
            Assert.That(_Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Count(c => c.Value.StartsWith(vm.Name, StringComparison.Ordinal)), Is.EqualTo(1),
                "même connexion reprise");
            Assert.That(_Guacamole.ReadableBy(Owner), Does.Contain(created[0].Key));
        });
        await DeleteAsync(env.Id);
    }

    [Test]
    public async Task Delete_WhenGuacamoleIsDown_ShouldStillDeleteTheEnvironmentWithAWarningAndAnAuditedFailure()
    {
        var env = await CreateAsync("rdp-panne");
        var vm = env.Vms.Single();
        var link = await OpenAsync(env.Id, vm.VmId);
        var id = _Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Single(c => c.Value == link.ConnectionName).Key;

        await SaveGuacamoleAsync(GuacamoleSettings(url: "http://dead-guacamole.test/guacamole"));
        try
        {
            var deleting = await SendAsync<LaboEnvironmentDto>(HttpMethod.Delete, $"/api/labo/environments/{env.Id}", null);
            var job = await WaitJobAsync(deleting.JobId!, JobState.Warning);
            var gone = await _Client.GetAsync($"/api/labo/environments/{env.Id}");
            var failure = (await AuditAsync()).FirstOrDefault(e => e is { Success: false } && e.EntityId == env.Id);

            Assert.Multiple(() =>
            {
                Assert.That(job.Steps.Single(s => s.Label == "Retirer les connexions Guacamole").Message, Does.Contain("à supprimer à la main"));
                Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "environnement supprimé malgré Guacamole en panne");
                Assert.That(failure?.Details, Does.Contain("injoignable"), "échec audité");
                Assert.That(_Guacamole.ConnectionsIn(_Guacamole.LaboGroupId).Keys, Does.Contain(id), "connexion restée, signalée");
            });
        }
        finally
        {
            await SaveGuacamoleAsync(GuacamoleSettings());
        }

        await DeleteInGuacamoleAsync(id);
    }

    // ------------------------------------------------------------------------------------------- Outils

    private sealed record ErrorResult(HttpStatusCode Status, ErrorDetail Error);

    private static IntegrationUpsertRequest GuacamoleSettings(string url = ServicesUrl + "/guacamole") => new()
    {
        Enabled = true, Url = url, Username = "wilco", Secret = GuacamolePassword, Options = new IntegrationOptions { PublicUrl = GuacamolePublicUrl }
    };

    private IDbContextFactory<WilcoDbContext> Contexts() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task SaveGuacamoleAsync(IntegrationUpsertRequest request)
    {
        var response = await _Client.PutAsJsonAsync($"/api/integrations/{IntegrationType.Guacamole}", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<IntegrationDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
    }

    private Task<LaboSettingsDto> SaveLaboAsync(bool enabled) =>
        SendAsync<LaboSettingsDto>(HttpMethod.Put, "/api/labo/admin/settings", new LaboSettingsDto
        {
            DatacenterId = _Datacenter.Id, Pool = "labo", Bridge = "vmbr1", GuacamoleEnabled = enabled, GuacamoleGroup = _Guacamole.LaboGroupId
        });

    private async Task<LaboEnvironmentDto> CreateAsync(string name)
    {
        var created = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { ModelId = _Model.Id, Name = name, Days = 5 });
        await WaitJobAsync(created.JobId!);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var env = await GetAsync<LaboEnvironmentDto>($"/api/labo/environments/{created.Id}");
            if (env.Vms.Count > 0 && env.Vms.All(v => v.Ip is not null))
                return env;
            await Task.Delay(100);
        }

        Assert.Fail($"Adresse des VM de {name} inconnue à temps");
        return null!;
    }

    private async Task DeleteAsync(string id)
    {
        var deleting = await SendAsync<LaboEnvironmentDto>(HttpMethod.Delete, $"/api/labo/environments/{id}", null);
        await WaitJobAsync(deleting.JobId!);
    }

    private Task<HttpResponseMessage> PostOpenAsync(string id, int vmId) =>
        _Client.PostAsJsonAsync($"/api/labo/environments/{id}/vms/{vmId}/guacamole", new { });

    private Task<LaboGuacamoleLinkDto> OpenAsync(string id, int vmId) =>
        SendAsync<LaboGuacamoleLinkDto>(HttpMethod.Post, $"/api/labo/environments/{id}/vms/{vmId}/guacamole", new { });

    /// <summary>Deletion "by hand" in the fake Guacamole, through its API (service account token).</summary>
    private async Task DeleteInGuacamoleAsync(string id)
    {
        using var guacamole = _Services.GetTestServer().CreateClient();
        using var login = await guacamole.PostAsync("/guacamole/api/tokens", new FormUrlEncodedContent([
            KeyValuePair.Create("username", "wilco"), KeyValuePair.Create("password", GuacamolePassword)
        ]));
        var token = JsonNode.Parse(await login.Content.ReadAsStringAsync())!["authToken"]!.GetValue<string>();
        using var deleted = await guacamole.DeleteAsync($"/guacamole/api/session/data/{FakeGuacamoleState.DataSource}/connections/{id}?token={token}");
        Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync() =>
        (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.LaboRdpBrowser}")).Items;

    private static async Task<ErrorResult> ErrorAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
            Assert.That(body?.Success, Is.False, "refus attendu");
            return new ErrorResult(response.StatusCode, body!.Error!);
        }
    }

    private async Task<LaboEnvironmentDto> WaitStatusAsync(string id, string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var env = await GetAsync<LaboEnvironmentDto>($"/api/labo/environments/{id}");
            if (env.Vms.Count > 0 && env.Vms.All(v => v.Status == status))
                return env;
            await Task.Delay(100);
        }

        Assert.Fail($"VM de {id} pas « {status} » à temps");
        return null!;
    }

    private async Task<JobDto> WaitJobAsync(string id, JobState expected = JobState.Ok)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished)
            {
                Assert.That(job.State, Is.EqualTo(expected), string.Join(" | ", job.Steps.Where(s => s.Message is not null).Select(s => s.Label + " : " + s.Message)));
                return job;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Job {id} non terminé à temps");
        return null!;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
