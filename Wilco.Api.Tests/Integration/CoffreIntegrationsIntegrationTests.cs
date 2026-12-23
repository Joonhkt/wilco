using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Services;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Integration secrets in the connector vault on PostgreSQL: webhooks (address and secret), SMTP / Teams /
///     Odoo, reverse proxy, firewall, UniFi, Docker key, AI API key. Stored in the vault on save, empty column, read back by the
///     core from the shared vault, never in a response or an audit; single and idempotent transfer from an earlier database, rollback,
///     erasure with the row.
/// </summary>
[TestFixture]
public sealed class CoffreIntegrationsIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private const string Secret = "secret-integration-coffre-2026";
    private const string HookUrl = "https://hooks.test/webhook/jeton-secret-coffre";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Client.Dispose();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private ICoffreSecrets Coffre => _Factory.Services.GetRequiredService<ICoffreSecrets>();
    private CoffreTransfert Transfert => _Factory.Services.GetRequiredService<CoffreTransfert>();
    private IEncryptionService Encryption => _Factory.Services.GetRequiredService<IEncryptionService>();
    private IDbContextFactory<WilcoDbContext> Contexts => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private static string? Vault(ICoffreSecrets coffre, string colonne, string id) => coffre.Lire(SecretsIntegrations.Cle(colonne, id));

    [Test]
    public async Task SaveWebhook_WhenAnAddressAndASecretAreGiven_ShouldKeepThemInTheVaultOnlyAndEraseThemWithTheWebhook()
    {
        var response = await _Client.PostAsJsonAsync("/api/webhooks",
            new WebhookRequest { Name = "Coffre", Format = WebhookFormat.Json, Url = HookUrl, Secret = Secret }, ApiFactory.Json);
        var raw = await response.Content.ReadAsStringAsync();
        var row = await SingleAsync(db => db.Webhooks);
        var target = (await _Factory.Services.GetRequiredService<IWebhookStore>().GetTargetsAsync(CancellationToken.None)).Single();

        await _Client.DeleteAsync($"/api/webhooks/{row.Id}");

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), raw);
            Assert.That((row.Url, row.Secret), Is.EqualTo(("", "")), "ni adresse ni secret dans la base du cœur");
            Assert.That((target.Url, target.Secret), Is.EqualTo((HookUrl, Secret)), "relus au coffre");
            Assert.That(target.Webhook.HasSecret, Is.True);
            Assert.That(raw, Does.Not.Contain(Secret).And.Not.Contain("jeton-secret-coffre"));
            Assert.That(await AuditTextAsync(), Does.Not.Contain(Secret).And.Not.Contain("jeton-secret-coffre"));
            Assert.That(Vault(Coffre, SecretsIntegrations.WebhookUrl, row.Id), Is.Null, "webhook supprimé : retiré du coffre");
            Assert.That(Vault(Coffre, SecretsIntegrations.WebhookSecret, row.Id), Is.Null);
        });
    }

    [Test]
    public async Task Save_WhenProxyFirewallUnifiIntegrationAndAiKeyAreSaved_ShouldKeepTheirSecretsInTheVaultOnly()
    {
        var proxy = (await _Factory.Services.GetRequiredService<IReverseProxyStore>().SaveAsync(null,
            new ReverseProxyRequest { Name = "traefik", Kind = ReverseProxyKind.Traefik, Address = "https://traefik.test", Username = "admin", Secret = Secret },
            "test", CancellationToken.None))!;
        var network = _Factory.Services.GetRequiredService<INetworkAccessStore>();
        var firewall = (await network.SaveFirewallAsync(null,
            new NetworkFirewallRequest { Name = "pf", GatewayIp = "10.0.0.1", Address = "https://pf.test", Username = "api", Secret = Secret }, "test",
            CancellationToken.None))!;
        var unifi = (await network.SaveUnifiAsync(null, new NetworkUnifiRequest { Name = "unifi", Url = "https://unifi.test", ApiKey = Secret }, "test",
            CancellationToken.None))!;
        var integrations = _Factory.Services.GetRequiredService<IIntegrationStore>();
        await integrations.SaveAsync(IntegrationSettings.Default(IntegrationType.Teams) with { Enabled = true, Secret = Secret }, CancellationToken.None);
        var ai = _Factory.Services.GetRequiredService<IAiKeyStore>();
        await ai.SetAsync(Secret, new AppUser("user:jules", "jules@example.com", [], null, null), CancellationToken.None);
        ai.Forget();

        Assert.Multiple(async () =>
        {
            Assert.That(proxy.HasSecret && firewall.HasSecret && unifi.HasApiKey, Is.True, "toujours vus comme enregistrés");
            Assert.That((await SingleAsync(db => db.ReverseProxies)).Secret, Is.Empty);
            Assert.That((await SingleAsync(db => db.NetworkFirewalls)).Secret, Is.Empty);
            Assert.That((await SingleAsync(db => db.NetworkUnifiControllers)).ApiKey, Is.Empty);
            Assert.That((await SingleAsync(db => db.Integrations.Where(i => i.Type == IntegrationType.Teams))).Secret, Is.Empty);
            Assert.That((await SingleAsync(db => db.AppSettings.Where(s => s.Key == AiKeyStore.RowKey))).Value, Is.Empty);
            Assert.That((await _Factory.Services.GetRequiredService<IReverseProxyStore>().GetTargetsAsync(CancellationToken.None)).Single().Secret,
                Is.EqualTo(Secret));
            Assert.That((await network.GetFirewallTargetsAsync(CancellationToken.None)).Single().Secret, Is.EqualTo(Secret));
            Assert.That((await network.GetUnifiTargetsAsync(CancellationToken.None)).Single().ApiKey, Is.EqualTo(Secret));
            Assert.That((await integrations.GetAsync(IntegrationType.Teams, CancellationToken.None)).Secret, Is.EqualTo(Secret));
            Assert.That(await ai.GetAsync(CancellationToken.None), Is.EqualTo(Secret));
        });

        await network.DeleteUnifiAsync(unifi.Id, CancellationToken.None);
        await ai.DeleteAsync(new AppUser("user:jules", "jules@example.com", [], null, null), CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(Vault(Coffre, SecretsIntegrations.Unifi, unifi.Id), Is.Null, "contrôleur supprimé : clé retirée du coffre");
            Assert.That(Vault(Coffre, SecretsIntegrations.Ia, AiKeyStore.RowKey), Is.Null);
        });
    }

    [Test]
    public async Task Transferer_WhenIntegrationSecretsAreInLegacyColumns_ShouldMoveThemToTheVaultAndBeIdempotent()
    {
        await SeedLegacyAsync();

        var premier = await Transfert.TransfererAsync(CancellationToken.None);
        var second = await Transfert.TransfererAsync(CancellationToken.None);

        await using var db = await Contexts.CreateDbContextAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(premier, Is.GreaterThanOrEqualTo(8));
            Assert.That(second, Is.Zero, "rien à refaire au démarrage suivant");
            Assert.That(await db.Webhooks.CountAsync(w => w.Url != "" || w.Secret != ""), Is.Zero, "aucun secret de webhook en base");
            Assert.That(await db.Integrations.CountAsync(i => i.Secret != null && i.Secret != ""), Is.Zero);
            Assert.That(await db.ReverseProxies.CountAsync(r => r.Secret != ""), Is.Zero);
            Assert.That(await db.NetworkFirewalls.CountAsync(r => r.Secret != ""), Is.Zero);
            Assert.That(await db.NetworkUnifiControllers.CountAsync(r => r.ApiKey != ""), Is.Zero);
            Assert.That(await db.DockerKeys.CountAsync(k => k.PrivateKey != ""), Is.Zero, "aucune clé privée Docker en base");
            Assert.That(await db.AppSettings.CountAsync(s => s.Key == AiKeyStore.RowKey && s.Value != ""), Is.Zero);
            Assert.That(Vault(Coffre, SecretsIntegrations.WebhookUrl, "w1"), Is.EqualTo(HookUrl));
            Assert.That(Vault(Coffre, SecretsIntegrations.WebhookSecret, "w1"), Is.EqualTo(Secret));
            Assert.That(Vault(Coffre, SecretsIntegrations.Integrations, nameof(IntegrationType.Teams)), Is.EqualTo(Secret));
            Assert.That(Vault(Coffre, SecretsIntegrations.Docker, "1"), Is.EqualTo(DockerPem));
            Assert.That(await _Factory.Services.GetRequiredService<IWebhookStore>().GetTargetsAsync(CancellationToken.None),
                Has.Exactly(1).Matches<WebhookTarget>(t => t!.Url == HookUrl && t.Secret == Secret), "lus au coffre après transfert");
        });
    }

    [Test]
    public async Task Transferer_WhenALegacySecretCannotBeDecrypted_ShouldLeaveItInTheDatabaseAndStillStart()
    {
        await using (var db = await Contexts.CreateDbContextAsync())
        {
            db.ReverseProxies.Add(new ReverseProxyRow { Id = "abime", Name = "abimé", Kind = "Traefik", Address = "https://x.test", Username = "u", Secret = "pas-chiffre" });
            await db.SaveChangesAsync();
        }

        var count = await Transfert.TransfererAsync(CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(count, Is.Zero);
            Assert.That((await SingleAsync(db => db.ReverseProxies)).Secret, Is.EqualTo("pas-chiffre"), "laissé, « à ressaisir » comme avant");
        });
    }

    [Test]
    public async Task RetourBase_WhenTheVaultHoldsIntegrationSecrets_ShouldWriteThemBackEncryptedThenTransferEmptiesThemAgain()
    {
        await SeedLegacyAsync();
        await Transfert.TransfererAsync(CancellationToken.None);

        var copies = await Transfert.RetourBaseAsync(CancellationToken.None);
        WebhookRow hook;
        DockerKeyRow docker;
        await using (var db = await Contexts.CreateDbContextAsync())
            (hook, docker) = (await db.Webhooks.SingleAsync(), await db.DockerKeys.SingleAsync());
        await Transfert.TransfererAsync(CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(copies, Is.GreaterThanOrEqualTo(8));
            Assert.That(Encryption.Decrypt(hook.Url), Is.EqualTo(HookUrl), "une version d'avant relit sa colonne chiffrée par la clé maîtresse");
            Assert.That(Encryption.Decrypt(hook.Secret!), Is.EqualTo(Secret));
            Assert.That(Encryption.Decrypt(docker.PrivateKey), Is.EqualTo(DockerPem));
            Assert.That((await SingleAsync(db => db.Webhooks)).Url, Is.Empty);
            Assert.That(Vault(Coffre, SecretsIntegrations.Docker, "1"), Is.EqualTo(DockerPem), "le coffre garde ses secrets");
        });
    }

    [Test]
    public async Task ExportImport_WhenIntegrationSecretsAreInTheVault_ShouldCarryThemEncryptedAndPutThemBackInTheVault()
    {
        await SeedLegacyAsync();
        await Transfert.TransfererAsync(CancellationToken.None);
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Integrations], Secrets = ConfigurationSecrets.Encrypted, Password = "mot-de-passe-export" });
        var integrations = _Factory.Services.GetRequiredService<IIntegrationStore>();
        await integrations.SaveAsync(await integrations.GetAsync(IntegrationType.Teams, CancellationToken.None) with { Secret = "change-apres-export" },
            CancellationToken.None);

        await ImportVerifiedAsync(new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Password = "mot-de-passe-export",
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Integrations] = ConfigurationImportMode.Merge }
        });

        Assert.Multiple(async () =>
        {
            Assert.That(Convert.FromBase64String(export.ContentBase64), Is.Not.Empty);
            Assert.That((await integrations.GetAsync(IntegrationType.Teams, CancellationToken.None)).Secret, Is.EqualTo(Secret), "remis depuis le fichier");
            Assert.That((await SingleAsync(db => db.Integrations.Where(i => i.Type == IntegrationType.Teams))).Secret, Is.Empty, "et ressorti de la base");
            Assert.That((await _Factory.Services.GetRequiredService<IReverseProxyStore>().GetTargetsAsync(CancellationToken.None)).Single().Secret,
                Is.EqualTo(Secret), "secret du coffre exporté puis gardé");
        });
    }

    private async Task<ConfigurationImportReportDto> ImportVerifiedAsync(ConfigurationImportRequest request)
    {
        var verified = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        return await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = verified.VerificationToken });
    }

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _Client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }

    /// <summary>Loki identifier, Prometheus token and Grafana token: same storage (vault, empty row, erasure with the row).</summary>
    [Test]
    public async Task Set_WhenLokiPrometheusAndGrafanaSecretsAreSaved_ShouldKeepThemInTheVaultOnlyAndEraseThemOnDelete()
    {
        var user = new AppUser("user:jules", "jules@example.com", [], null, null);
        var loki = _Factory.Services.GetRequiredService<ILokiCredentialStore>();
        var prometheus = _Factory.Services.GetRequiredService<IPrometheusKeyStore>();
        var grafana = _Factory.Services.GetRequiredService<IGrafanaTokenStore>();
        (string Colonne, string Ligne)[] lignes =
        [
            (SecretsIntegrations.Ia, SecretsIntegrations.LokiRow), (SecretsIntegrations.Settings, PrometheusKeyStore.RowKey),
            (SecretsIntegrations.Settings, GrafanaTokenStore.RowKey)
        ];
        Assert.Multiple(async () =>
        {
            Assert.That(await loki.GetAsync(CancellationToken.None), Is.Null);
            Assert.That(await loki.HasAsync(CancellationToken.None), Is.False);
            Assert.That(await prometheus.GetAsync(CancellationToken.None), Is.Null);
            Assert.That(await prometheus.ExistsAsync(CancellationToken.None), Is.False);
            Assert.That(await grafana.GetAsync(CancellationToken.None), Is.Null);
            Assert.That(await grafana.HasAsync(CancellationToken.None), Is.False);
        });

        // Two writes: the row is created, then updated.
        foreach (var secret in new[] { "premier-" + Secret, Secret })
        {
            await loki.SetAsync(secret, user, CancellationToken.None);
            await prometheus.SetAsync(secret, user, CancellationToken.None);
            await grafana.SetAsync(secret, user, CancellationToken.None);
        }

        Assert.Multiple(async () =>
        {
            Assert.That(await loki.GetAsync(CancellationToken.None), Is.EqualTo(Secret));
            Assert.That(await loki.HasAsync(CancellationToken.None), Is.True);
            Assert.That(await prometheus.GetAsync(CancellationToken.None), Is.EqualTo(Secret));
            Assert.That(await prometheus.ExistsAsync(CancellationToken.None), Is.True);
            Assert.That(await grafana.GetAsync(CancellationToken.None), Is.EqualTo(Secret));
            Assert.That(await grafana.HasAsync(CancellationToken.None), Is.True);
            foreach (var (colonne, ligne) in lignes)
            {
                var row = await SingleAsync(db => db.AppSettings.Where(s => s.Key == ligne));
                Assert.That(row.Value, Is.Empty, ligne);
                Assert.That(row.UpdatedBy, Is.EqualTo(user.Email), ligne);
                Assert.That(Vault(Coffre, colonne, ligne), Is.Not.Null, ligne);
            }
        });

        await loki.DeleteAsync(user, CancellationToken.None);
        await prometheus.DeleteAsync(CancellationToken.None);
        await grafana.DeleteAsync(CancellationToken.None);
        await using var db = await Contexts.CreateDbContextAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(await loki.GetAsync(CancellationToken.None), Is.Null);
            Assert.That(await prometheus.ExistsAsync(CancellationToken.None), Is.False);
            Assert.That(await grafana.HasAsync(CancellationToken.None), Is.False);
            foreach (var (colonne, ligne) in lignes)
            {
                Assert.That(await db.AppSettings.AnyAsync(s => s.Key == ligne), Is.False, ligne);
                Assert.That(Vault(Coffre, colonne, ligne), Is.Null, ligne);
            }
        });
    }

    private const string DockerPem = "-----BEGIN OPENSSH PRIVATE KEY-----\nancienne-cle-docker\n-----END OPENSSH PRIVATE KEY-----";

    /// <summary>Database from before the vault: each integration secret encrypted by the master key in its column.</summary>
    private async Task SeedLegacyAsync()
    {
        var chiffre = Encryption.Encrypt(Secret)!;
        await using var db = await Contexts.CreateDbContextAsync();
        db.Webhooks.Add(new WebhookRow { Id = "w1", Name = "w", Format = "Json", Url = Encryption.Encrypt(HookUrl)!, Host = "hooks.test", Secret = chiffre });
        db.Integrations.RemoveRange(db.Integrations.Where(i => i.Type == IntegrationType.Teams));
        db.Integrations.Add(new IntegrationRow { Type = IntegrationType.Teams, Url = "", Username = "", Secret = chiffre, Options = "{}" });
        db.ReverseProxies.Add(new ReverseProxyRow { Id = "p1", Name = "p", Kind = "Traefik", Address = "https://p.test", Username = "u", Secret = chiffre });
        db.NetworkFirewalls.Add(new NetworkFirewallRow
        {
            Id = "f1", Name = "f", GatewayIp = "10.0.0.1", Kind = "PfSense", Mode = "Api", Address = "https://f.test", Username = "u", Secret = chiffre
        });
        db.NetworkUnifiControllers.Add(new NetworkUnifiRow { Id = "u1", Name = "u", Url = "https://u.test", Site = "default", ApiKey = chiffre });
        db.DockerKeys.Add(new DockerKeyRow
        {
            PrivateKey = Encryption.Encrypt(DockerPem)!, PublicKey = "ssh-ed25519 AAAA", Fingerprint = "SHA256:x", CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "t"
        });
        db.AppSettings.Add(new SettingRow { Key = AiKeyStore.RowKey, Value = chiffre, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "t" });
        await db.SaveChangesAsync();
    }

    private async Task<T> SingleAsync<T>(Func<WilcoDbContext, IQueryable<T>> query) where T : class
    {
        await using var db = await Contexts.CreateDbContextAsync();
        return await query(db).AsNoTracking().SingleAsync();
    }

    private async Task<string> AuditTextAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return JsonSerializer.Serialize(await db.AuditLog.AsNoTracking().ToListAsync());
    }
}
