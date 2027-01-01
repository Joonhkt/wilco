using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     A secret of the vault only goes where it was typed for: deletion of a datacenter, import of a file, settings and saves refused by the
///     database never leave it beside another address.
/// </summary>
[TestFixture]
public sealed class SecretDestinationIntegrationTests
{
    private const string Kept = "kept-secret";

    private static readonly AppUser _User = new("user:am", "am@example.com", [], null, null);

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task UpdateProvider_WhenItsAddressAndApplicationChange_ShouldNameBothInTheAudit()
    {
        var store = Service<ISignInMethodStore>();
        var request = new SignInProviderRequest { Kind = SignInProviderKind.Other, ButtonName = "Sso", Issuer = "https://old.example.com", ClientId = "app-old", Secret = "s1" };
        var added = await store.AddProviderAsync(request, _User, CancellationToken.None);
        async Task<string> LastAsync() =>
            (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.SignInMethod}", ApiFactory.Json))!.Data!.Items[0].Details!;

        await store.UpdateProviderAsync(added.Id, request with { ButtonName = "Renamed", Secret = null }, _User, CancellationToken.None);
        var renamed = await LastAsync();
        await store.UpdateProviderAsync(added.Id, request with { Issuer = "https://new.example.com", ClientId = "app-new", Secret = "s2" }, _User, CancellationToken.None);
        var moved = await LastAsync();
        await store.DeleteProviderAsync(added.Id, _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(renamed, Does.Contain("Renamed").And.Not.Contain("example.com").And.Not.Contain("app-old"));
            Assert.That(moved, Does.Contain("https://old.example.com").And.Contain("https://new.example.com").And.Contain("app-old → app-new"));
            Assert.That(moved, Does.Not.Contain("s2"));
        });
    }

    private T Service<T>() where T : notnull => _Factory.Services.GetRequiredService<T>();

    private ICoffreSecrets Vault => Service<ICoffreSecrets>();

    private Task<WilcoDbContext> DbAsync() => Service<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private static DatacenterRecord Record(string id, EndpointKind kind = EndpointKind.Pve, DatacenterProtection protection = DatacenterProtection.Test) => new()
    {
        Id = id, Name = "DC " + id, Kind = kind, ApiUrl = $"https://{id}.example.test:8006", TokenId = "wilco@pve!wilco", TokenSecret = Kept, Protection = protection,
        TlsFingerprint = "AA:BB", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
    };

    private async Task<string> DatacenterAsync(EndpointKind kind = EndpointKind.Pve, DatacenterProtection protection = DatacenterProtection.Test)
    {
        var id = "dc" + Guid.NewGuid().ToString("N")[..8];
        if (kind == EndpointKind.Pve)
            await Service<IDatacenterRepository>().InsertAsync(Record(id, kind, protection), CancellationToken.None);
        else
            await Service<IPbsServerRepository>().InsertAsync(Record(id, kind, protection), CancellationToken.None);
        return id;
    }

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _Client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }

    private async Task<string> ExportAsync(string part) =>
        (await PostAsync<ConfigurationExportDto>("/api/configuration/export", new ConfigurationExportRequest { Parts = [part], Secrets = ConfigurationSecrets.Excluded })).ContentBase64;

    private static ConfigurationImportRequest Request(string content, string part, ConfigurationImportMode mode = ConfigurationImportMode.Merge) =>
        new() { ContentBase64 = content, Modes = new Dictionary<string, ConfigurationImportMode> { [part] = mode } };

    private Task<ConfigurationImportReportDto> CheckAsync(ConfigurationImportRequest request) =>
        PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);

    private async Task<ConfigurationImportReportDto> ImportAsync(ConfigurationImportRequest request) =>
        await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = (await CheckAsync(request)).VerificationToken });

    /// <summary>The export with each row of <paramref name="table" /> passed through <paramref name="edit" />.</summary>
    private static string Edited(string content, string table, Action<JsonObject> edit)
    {
        var package = ConfigurationPackage.Read(Convert.FromBase64String(content), 1 << 26);
        foreach (var part in package.Parts.Values)
            foreach (var row in ConfigurationPackage.Rows(part, table))
                edit(row);
        return Convert.ToBase64String(ConfigurationPackage.Write(package.Manifest, package.Parts));
    }

    // ------------------------------------------------------------------ datacenter

    [Test]
    public async Task DeleteAsync_WhenTheDatacenterHasPersonalAndProvisioningTokens_ShouldEraseThemAllAndKeepTheOthers()
    {
        var (gone, stays) = (await DatacenterAsync(), await DatacenterAsync());
        CleSecret[] Keys(string id) =>
        [
            CleSecret.DuPointAcces(id), CleSecret.DuProvisionnement(id), CleSecret.DeLaPersonne(id, "user:am", "wilco"), CleSecret.DeLaFinDuJeton(id, "user:am", "wilco"),
            CleSecret.DuLien(id, "user:am")
        ];
        foreach (var key in Keys(gone).Concat(Keys(stays)))
            Vault.Ecrire(key, Kept);

        await Service<IDatacenterRepository>().DeleteAsync(gone, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Keys(gone).Where(k => Vault.Lire(k) is not null), Is.Empty);
            Assert.That(Keys(stays).Where(k => Vault.Lire(k) is null), Is.Empty);
        });
    }

    [Test]
    public async Task UpdateAsync_WhenTheDatabaseRefusesTheRow_ShouldKeepThePreviousTokenInTheVault()
    {
        var id = await DatacenterAsync();
        var other = await DatacenterAsync();
        var record = (await Service<IDatacenterRepository>().GetAsync(id, CancellationToken.None))!;
        var taken = (await Service<IDatacenterRepository>().GetAsync(other, CancellationToken.None))!.Name;

        await Assert.CatchAsync(() => Service<IDatacenterRepository>().UpdateAsync(
            record with { Name = taken, ApiUrl = "https://elsewhere.example.test:8006", TokenSecret = "new-secret" }, CancellationToken.None));

        Assert.That(Vault.Lire(CleSecret.DuPointAcces(id)), Is.EqualTo(Kept));
    }

    [TestCase("https://elsewhere.example.test:8006", true)]
    [TestCase(null, false)]
    public async Task UpdateAsync_WhenTheAddressOfTheDatacenterChanges_ShouldForgetTheTokensOfItsPeople(string? address, bool cleared)
    {
        var id = await DatacenterAsync();
        CleSecret[] keys = [CleSecret.DuProvisionnement(id), CleSecret.DeLaPersonne(id, "user:am", "wilco"), CleSecret.DuLien(id, "user:am")];
        foreach (var key in keys)
            Vault.Ecrire(key, Kept);
        var record = (await Service<IDatacenterRepository>().GetAsync(id, CancellationToken.None))!;

        await Service<IDatacenterRepository>().UpdateAsync(record with { ApiUrl = address ?? record.ApiUrl, Name = record.Name + " bis", TokenSecret = "typed-again" },
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(keys.Count(k => Vault.Lire(k) is null), Is.EqualTo(cleared ? keys.Length : 0));
            Assert.That(Vault.Lire(CleSecret.DuPointAcces(id)), Is.EqualTo("typed-again"));
        });
    }

    // ------------------------------------------------------------------ import

    [Test]
    public async Task ImportAsync_WhenANewRowComesWithoutItsSecret_ShouldNotFindTheOneLeftUnderItsId()
    {
        var id = await DatacenterAsync();
        var content = await ExportAsync(ConfigurationParts.Datacenters);
        await Service<IDatacenterRepository>().DeleteAsync(id, CancellationToken.None);
        Vault.Ecrire(CleSecret.DuPointAcces(id), "left-behind");

        await ImportAsync(Request(content, ConfigurationParts.Datacenters));

        await using var db = await DbAsync();
        Assert.That(await db.Endpoints.AnyAsync(e => e.Id == id), Is.True);
        Assert.That(Vault.Lire(CleSecret.DuPointAcces(id)), Is.Null);
    }

    [TestCase(nameof(EndpointRow.FallbackUrls), """["https://elsewhere.example.test:8006"]""", true)]
    [TestCase(nameof(EndpointRow.VerifyTls), "false", true)]
    [TestCase(nameof(EndpointRow.TlsFingerprint), "\"CC:DD\"", true)]
    [TestCase(nameof(EndpointRow.TlsCaCertificate), "\"-----BEGIN CERTIFICATE-----\"", true)]
    [TestCase(nameof(EndpointRow.Description), "\"other words\"", false)]
    public async Task ImportAsync_WhenTheFileChangesWhereATokenGoes_ShouldClearTheKeptToken(string property, string value, bool cleared)
    {
        var id = await DatacenterAsync();
        Vault.Ecrire(CleSecret.DuProvisionnement(id), Kept);
        var content = Edited(await ExportAsync(ConfigurationParts.Datacenters), "Endpoints", row => row[property] = JsonNode.Parse(value));

        await ImportAsync(Request(content, ConfigurationParts.Datacenters));

        Assert.Multiple(() =>
        {
            Assert.That(Vault.Lire(CleSecret.DuPointAcces(id)), cleared ? Is.Null : Is.EqualTo(Kept));
            Assert.That(Vault.Lire(CleSecret.DuProvisionnement(id)), cleared ? Is.Null : Is.EqualTo(Kept), "jeton de la même adresse");
        });
    }

    [TestCase("Integrations", nameof(IntegrationRow.Port), "2525")]
    [TestCase("Integrations", nameof(IntegrationRow.Options), "\"{\\\"skipTlsVerification\\\":true}\"")]
    [TestCase("ReverseProxies", nameof(ReverseProxyRow.SkipTlsVerification), "true")]
    [TestCase("ReverseProxies", nameof(ReverseProxyRow.Port), "8081")]
    public async Task ImportAsync_WhenTheFileChangesHowAnIntegrationIsReached_ShouldClearItsKeptSecret(string table, string property, string value)
    {
        var secrets = Service<SecretsIntegrations>();
        await using (var db = await DbAsync())
        {
            db.Integrations.Add(new IntegrationRow { Type = IntegrationType.Smtp, Url = "smtp.example.test", Port = 587, Username = "am", Secret = "" });
            db.ReverseProxies.Add(new ReverseProxyRow { Id = "traefik", Name = "traefik", Kind = "Traefik", Address = "https://traefik.example.test", Username = "am", Secret = "" });
            await db.SaveChangesAsync();
        }

        secrets.Ranger(SecretsIntegrations.Integrations, nameof(IntegrationType.Smtp), Kept);
        secrets.Ranger(SecretsIntegrations.ReverseProxies, "traefik", Kept);
        var content = Edited(await ExportAsync(ConfigurationParts.Integrations), table, row => row[property] = JsonNode.Parse(value));

        await ImportAsync(Request(content, ConfigurationParts.Integrations));

        var changed = table == "Integrations";
        Assert.Multiple(() =>
        {
            Assert.That(Vault.Lire(SecretsIntegrations.Cle(SecretsIntegrations.Integrations, nameof(IntegrationType.Smtp))), changed ? Is.Null : Is.EqualTo(Kept));
            Assert.That(Vault.Lire(SecretsIntegrations.Cle(SecretsIntegrations.ReverseProxies, "traefik")), changed ? Is.EqualTo(Kept) : Is.Null);
        });
    }

    [TestCase("https://elsewhere.example.test:3100", false)]
    [TestCase("https://loki.example.test:3100/", true)]
    public async Task ImportAsync_WhenTheFileChangesTheAddressOfLoki_ShouldForgetItsSecret(string address, bool stays)
    {
        await Service<ISettingsService>().SetAsync(LokiSettings.Url.Key, "https://loki.example.test:3100", _User, CancellationToken.None);
        await Service<ILokiCredentialStore>().SetAsync(Kept, _User, CancellationToken.None);
        var content = Edited(await ExportAsync(ConfigurationParts.Settings), "AppSettings", row =>
        {
            if (row["Key"]!.GetValue<string>() == LokiSettings.Url.Key)
                row["Value"] = address;
        });

        await ImportAsync(Request(content, ConfigurationParts.Settings));

        Assert.That(Service<ISettingsService>().GetText(LokiSettings.Url), Is.EqualTo(address));
        Assert.That(await Service<ILokiCredentialStore>().GetAsync(CancellationToken.None), stays ? Is.EqualTo(Kept) : Is.Null);
    }

    [TestCase(PrometheusKeyStore.RowKey, "https://elsewhere.example.test", false)]
    [TestCase(PrometheusKeyStore.RowKey, "https://metrics.example.test/", true)]
    [TestCase(GrafanaTokenStore.RowKey, "https://elsewhere.example.test", false)]
    [TestCase(GrafanaTokenStore.RowKey, "https://metrics.example.test/", true)]
    public async Task ImportAsync_WhenTheFileChangesTheAddressOfAMonitoringTool_ShouldForgetItsSecret(string secretRow, string address, bool stays)
    {
        var setting = SecretDestinations.BoundSettings[secretRow];
        await Service<ISettingsService>().SetAsync(setting.Key, "https://metrics.example.test", _User, CancellationToken.None);
        var key = SecretsIntegrations.Cle(SecretsIntegrations.Settings, secretRow);
        if (secretRow == GrafanaTokenStore.RowKey)
            await Service<IGrafanaTokenStore>().SetAsync(Kept, _User, CancellationToken.None);
        else
            await Service<IPrometheusKeyStore>().SetAsync(Kept, _User, CancellationToken.None);
        var content = Edited(await ExportAsync(ConfigurationParts.Settings), "AppSettings", row =>
        {
            if (row["Key"]!.GetValue<string>() == setting.Key)
                row["Value"] = address;
        });

        var report = await ImportAsync(Request(content, ConfigurationParts.Settings));

        Assert.Multiple(() =>
        {
            Assert.That(Service<ISettingsService>().GetText(setting), Is.EqualTo(address));
            Assert.That(Vault.Lire(key), stays ? Is.EqualTo(Kept) : Is.Null);
            Assert.That(report.Parts.SelectMany(p => p.Warnings).Any(w => w.Contains(setting.Label, StringComparison.Ordinal)), Is.EqualTo(!stays), "secret oublié : annoncé");
        });
    }

    [Test]
    public async Task ImportAsync_WhenTheFileBringsASchedule_ShouldLeaveItSwitchedOffAndNotTouchTheSameOne()
    {
        var id = await DatacenterAsync(EndpointKind.Pve, DatacenterProtection.Test);

        async Task AddAsync(string name)
        {
            await using var db = await DbAsync();
            db.ActionSchedules.Add(new ActionScheduleRow
            {
                DatacenterId = id, Name = name, VmIdsJson = "[]", StepsJson = "[]", WhenJson = "{}", Active = true, NextRunAt = DateTimeOffset.UtcNow.AddDays(1), UserId = "u",
                UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}", Arming = "sceau"
            });
            await db.SaveChangesAsync();
        }

        await AddAsync("brought");
        await AddAsync("same");
        var content = await ExportAsync(ConfigurationParts.Schedules);
        await using (var db = await DbAsync())
            await db.ActionSchedules.Where(s => s.Name == "brought").ExecuteDeleteAsync();

        await ImportAsync(Request(content, ConfigurationParts.Schedules));

        await using var after = await DbAsync();
        var rows = await after.ActionSchedules.AsNoTracking().ToDictionaryAsync(s => s.Name);
        Assert.Multiple(() =>
        {
            Assert.That(rows["brought"].Active, Is.False);
            Assert.That((rows["brought"].Arming, rows["same"].Arming), Is.EqualTo(((string?)null, "sceau")), "l'accord ne voyage pas");
            Assert.That(rows["brought"].UserEmail, Is.Not.EqualTo("u@example.com"));
            Assert.That(rows["same"].Active, Is.True);
        });
    }

    [Test]
    public async Task ExportAsync_WhenABackupServerInProductionIsNotArmed_ShouldRefuseItsSecretAndListIt()
    {
        var id = await DatacenterAsync(EndpointKind.Pbs, DatacenterProtection.Production);

        var refused = await _Client.PostAsJsonAsync("/api/configuration/export", new ConfigurationExportRequest
        {
            Parts = [ConfigurationParts.Datacenters], Secrets = ConfigurationSecrets.Encrypted, Password = "mot-de-passe-export"
        }, ApiFactory.Json);
        var said = await refused.Content.ReadAsStringAsync();
        var summary = await Service<IConfigurationTransferService>().SummaryAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(said, Does.Contain(ApiErrorCodes.DatacenterLocked));
            Assert.That(JsonSerializer.Serialize(summary.Targets), Does.Contain(id));
        });
    }

    [Test]
    public async Task ImportAsync_WhenTheRequestIsCancelledAtTheCommit_ShouldStillReloadAndAudit()
    {
        await Service<ISettingsService>().SetAsync(LokiSettings.Url.Key, "https://loki.example.test:3100", _User, CancellationToken.None);
        var content = Edited(await ExportAsync(ConfigurationParts.Settings), "AppSettings", row =>
        {
            if (row["Key"]!.GetValue<string>() == LokiSettings.Url.Key)
                row["Value"] = "https://elsewhere.example.test:3100";
        });
        using var cancel = new CancellationTokenSource();
        var service = ActivatorUtilities.CreateInstance<ConfigurationTransferService>(_Factory.Services, new AtCommit(_Factory.ConnectionString, cancel.Cancel));
        var request = Request(content, ConfigurationParts.Settings);
        var check = await service.ImportAsync(request, apply: false, _User, CancellationToken.None);

        try
        {
            await service.ImportAsync(request with { VerificationToken = check.VerificationToken }, apply: true, _User, cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }

        await using var db = await DbAsync();
        var stored = await db.AppSettings.Where(s => s.Key == LokiSettings.Url.Key).Select(s => s.Value).SingleAsync();
        var audited = await Service<IAuditRepository>().QueryAsync(new AuditQuery { Action = AuditActions.ConfigurationImport, PageSize = 10 }, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(cancel.IsCancellationRequested, Is.True);
            Assert.That(stored, Does.Contain("elsewhere"), "écrit en base");
            Assert.That(Service<ISettingsService>().GetText(LokiSettings.Url), Is.EqualTo(stored));
            Assert.That(audited.Items.Count(i => i.Success), Is.EqualTo(2), "la vérification puis l'import");
        });
    }

    [Test]
    public async Task CheckAsync_WhenTheFileAddsAnAccountAndARight_ShouldNameThem()
    {
        string role;
        await using (var db = await DbAsync())
        {
            role = await db.Roles.Where(r => r.Id == Profiles.AdminInfra).Select(r => r.Name).SingleAsync();
            db.Users.Add(new UserRow { Id = "brought", Login = "brought.login", DisplayName = "Brought Person" });
            db.RoleAssignments.Add(new RoleAssignmentRow
            {
                PrincipalType = PrincipalType.User, PrincipalId = "brought", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All
            });
            await db.SaveChangesAsync();
        }

        var content = await ExportAsync(ConfigurationParts.Rights);
        await using (var db = await DbAsync())
        {
            await db.RoleAssignments.Where(a => a.PrincipalId == "brought").ExecuteDeleteAsync();
            await db.Users.Where(u => u.Id == "brought").ExecuteDeleteAsync();
        }

        var report = await CheckAsync(Request(content, ConfigurationParts.Rights));

        var said = string.Join("\n", report.Parts.Single().Warnings);
        Assert.Multiple(() =>
        {
            Assert.That(said, Does.Contain("brought.login"), "compte ajouté");
            Assert.That(said, Does.Contain(role), "droit ajouté");
        });
    }

    [Test]
    public async Task CheckAsync_WhenTheDatabaseWouldRefuseTheFile_ShouldSayItAndWriteNothing()
    {
        var (first, second) = (await DatacenterAsync(), await DatacenterAsync());
        var content = Edited(await ExportAsync(ConfigurationParts.Datacenters), "Endpoints", row => row["Name"] = "same name");

        var response = await _Client.PostAsJsonAsync("/api/configuration/verifier", Request(content, ConfigurationParts.Datacenters), ApiFactory.Json);
        var said = await response.Content.ReadAsStringAsync();

        await using var db = await DbAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), said);
        Assert.That(await db.Endpoints.CountAsync(e => e.Name == "same name"), Is.Zero);
        Assert.That(new[] { first, second }.Select(id => Vault.Lire(CleSecret.DuPointAcces(id))), Is.All.EqualTo(Kept));
    }

    [Test]
    public async Task CheckAsync_WhenDone_ShouldBeInTheAuditLog()
    {
        await CheckAsync(Request(await ExportAsync(ConfigurationParts.Datacenters), ConfigurationParts.Datacenters));

        var audited = await Service<IAuditRepository>().QueryAsync(new AuditQuery { Action = AuditActions.ConfigurationImport, PageSize = 10 }, CancellationToken.None);
        Assert.That(audited.Items, Has.Count.EqualTo(1));
    }

    // ------------------------------------------------------------------ settings and saves

    [TestCase(false)]
    [TestCase(true)]
    public async Task SetAsync_WhenTheAddressOfLokiChanges_ShouldForgetTheSecretBeforeTheNewAddressIsWritten(bool reset)
    {
        await Service<ISettingsService>().SetAsync(LokiSettings.Url.Key, "https://loki.example.test:3100", _User, CancellationToken.None);
        await Service<ILokiCredentialStore>().SetAsync(Kept, _User, CancellationToken.None);
        string? seen = Kept;
        var key = SecretsIntegrations.Cle(SecretsIntegrations.Ia, SecretsIntegrations.LokiRow);
        var contexts = new BeforeSettingWrite(_Factory.ConnectionString, LokiSettings.Url.Key, () => seen = Vault.Lire(key));
        using var settings = ActivatorUtilities.CreateInstance<SettingsService>(_Factory.Services, contexts, _Factory.Services);
        await settings.ReloadAsync(CancellationToken.None);

        if (reset)
            await settings.ResetAsync(LokiSettings.Url.Key, _User, CancellationToken.None);
        else
            await settings.SetAsync(LokiSettings.Url.Key, "https://elsewhere.example.test:3100", _User, CancellationToken.None);

        Assert.That(contexts.Seen, Is.True);
        Assert.That(seen, Is.Null, "au moment d'écrire l'adresse, l'ancien secret n'est plus là");
    }

    [Test]
    public async Task SaveAsync_WhenTheDatabaseRefusesTheRow_ShouldKeepTheSecretThatGoesWithTheOldRow()
    {
        var integrations = Service<IIntegrationStore>();
        var proxies = Service<IReverseProxyStore>();
        await integrations.SaveAsync(new IntegrationSettings { Type = IntegrationType.Smtp, Url = "smtp.example.test", Username = "am", Secret = Kept }, CancellationToken.None);
        var proxy = (await proxies.SaveAsync(null, new ReverseProxyRequest
        {
            Name = "traefik", Kind = ReverseProxyKind.Traefik, Address = "https://traefik.example.test", Username = "am", Secret = Kept
        }, "am", CancellationToken.None))!;
        await Service<ILokiCredentialStore>().SetAsync(Kept, _User, CancellationToken.None);
        var tooLong = new string('x', 600);

        await Assert.CatchAsync(() => integrations.SaveAsync(new IntegrationSettings { Type = IntegrationType.Smtp, Url = tooLong, Username = "am", Secret = "new" }, CancellationToken.None));
        await Assert.CatchAsync(() => proxies.SaveAsync(proxy.Id, new ReverseProxyRequest
        {
            Name = "traefik", Kind = ReverseProxyKind.Traefik, Address = tooLong, Username = "am", Secret = "new"
        }, "am", CancellationToken.None));
        await Assert.CatchAsync(() => Service<ILokiCredentialStore>().SetAsync("new", _User with { Email = tooLong }, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(Vault.Lire(SecretsIntegrations.Cle(SecretsIntegrations.Integrations, nameof(IntegrationType.Smtp))), Is.EqualTo(Kept));
            Assert.That(Vault.Lire(SecretsIntegrations.Cle(SecretsIntegrations.ReverseProxies, proxy.Id)), Is.EqualTo(Kept));
            Assert.That(Vault.Lire(SecretsIntegrations.Cle(SecretsIntegrations.Ia, SecretsIntegrations.LokiRow)), Is.EqualTo(Kept));
        });
    }

    /// <summary>Contexts where <paramref name="act" /> happens right after a commit: the request that goes away at that moment.</summary>
    private sealed class AtCommit(string connectionString, Action act) : IDbContextFactory<WilcoDbContext>
    {
        public WilcoDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<WilcoDbContext>();
            WilcoDbContextOptions.Configure(options, connectionString);
            return new WilcoDbContext(options.AddInterceptors(new Interceptor(act)).Options);
        }

        private sealed class Interceptor(Action act) : DbTransactionInterceptor
        {
            public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
            {
                act();
                return Task.CompletedTask;
            }
        }
    }

    /// <summary>Contexts where <paramref name="act" /> happens before the first write of the row <paramref name="key" /> of the settings.</summary>
    private sealed class BeforeSettingWrite(string connectionString, string key, Action act) : IDbContextFactory<WilcoDbContext>
    {
        public bool Seen { get; private set; }

        public WilcoDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<WilcoDbContext>();
            WilcoDbContextOptions.Configure(options, connectionString);
            return new WilcoDbContext(options.AddInterceptors(new Interceptor(command =>
            {
                if (Seen || command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) || !command.Parameters.Cast<DbParameter>().Any(p => p.Value as string == key))
                    return;
                Seen = true;
                act();
            })).Options);
        }

        private sealed class Interceptor(Action<DbCommand> before) : DbCommandInterceptor
        {
            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
            {
                before(command);
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
                InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                before(command);
                return ValueTask.FromResult(result);
            }
        }
    }
}
