using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Integration;

/// <summary>Rescue copy of the vault, texts that PostgreSQL refuses, writes of two people at once, trash and Lab grace period.</summary>
[TestFixture]
public sealed class StoredDataDefencesIntegrationTests
{
    private const string Secret = "secret-typed-for-this-address";

    private static readonly AppUser _User = new("user:am", "am@example.com", [], null, null);

    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private T Service<T>() where T : notnull => _Factory.Services.GetRequiredService<T>();

    private ICoffreSecrets Vault => Service<ICoffreSecrets>();

    private IDbContextFactory<WilcoDbContext> Contexts => Service<IDbContextFactory<WilcoDbContext>>();

    private Task<WilcoDbContext> DbAsync() => Contexts.CreateDbContextAsync();

    private CoffreSecoursService Rescue(IDbContextFactory<WilcoDbContext>? contexts = null) => new(contexts ?? Contexts, Vault, Service<CoffreTransfert>(),
        Service<AuditChainVault>(), Service<IEtatWilcoService>(), Service<IAuditService>(), Service<ISettingsService>(), TimeProvider.System,
        NullLogger<CoffreSecoursService>.Instance);

    private async Task<string> DatacenterAsync()
    {
        var id = "dc" + Guid.NewGuid().ToString("N")[..8];
        await Service<IDatacenterRepository>().InsertAsync(new DatacenterRecord
        {
            Id = id, Name = "DC " + id, ApiUrl = $"https://{id}.example.test:8006", TokenId = "wilco@pve!wilco", TokenSecret = Secret, Protection = DatacenterProtection.Test,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        }, CancellationToken.None);
        return id;
    }

    // ------------------------------------------------------------------ rescue copy

    [Test]
    public async Task RestoreAsync_WhenTheAddressChangedSinceTheCopy_ShouldNotPutTheOldSecretBeforeIt()
    {
        var (moved, kept) = (await DatacenterAsync(), await DatacenterAsync());
        using var rescue = Rescue();
        var code = (await rescue.CreerAsync(_User, CancellationToken.None)).Code;
        await using (var db = await DbAsync())
            await db.Endpoints.Where(e => e.Id == moved).ExecuteUpdateAsync(s => s.SetProperty(e => e.ApiUrl, "https://elsewhere.example.test:8006"));
        Vault.Effacer(CleSecret.DuPointAcces(moved));
        Vault.Effacer(CleSecret.DuPointAcces(kept));

        await rescue.RestaurerAsync(_User, code, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Vault.Lire(CleSecret.DuPointAcces(kept)), Is.EqualTo(Secret));
            Assert.That(Vault.Lire(CleSecret.DuPointAcces(moved)), Is.Null);
        });
    }

    [Test]
    public async Task RefreshAsync_WhenTheVaultLostASecret_ShouldKeepItInTheCopy()
    {
        var id = await DatacenterAsync();
        using var rescue = Rescue();
        var code = (await rescue.CreerAsync(_User, CancellationToken.None)).Code;
        Vault.Effacer(CleSecret.DuPointAcces(id));
        Vault.Ecrire(CleSecret.DeLaSignature(), "another-secret");

        await rescue.RafraichirAsync(CancellationToken.None);
        await rescue.RestaurerAsync(_User, code, CancellationToken.None);

        Assert.That(Vault.Lire(CleSecret.DuPointAcces(id)), Is.EqualTo(Secret));
    }

    [Test]
    public async Task CreateAsync_WhenTheRowIsWritten_ShouldNotHaveChangedTheKeyOfTheVaultYet()
    {
        using var rescue = Rescue();
        await rescue.CreerAsync(_User, CancellationToken.None);
        var before = Vault.Lire(CoffreSecoursService.DataKey);
        string? seen = null;
        var contexts = await BeforeWriteContexts.CreateAsync(Contexts, "coffre_secours", () =>
        {
            seen = Vault.Lire(CoffreSecoursService.DataKey);
            return Task.CompletedTask;
        });
        using var again = Rescue(contexts);

        await again.CreerAsync(_User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(contexts.Acted, Is.True);
            Assert.That(seen, Is.EqualTo(before));
            Assert.That(Vault.Lire(CoffreSecoursService.DataKey), Is.Not.EqualTo(before));
        });
    }

    [Test]
    public async Task KnownKeys_WhenTheClientDirectoryHasASecret_ShouldHoldIt()
    {
        await using (var db = await DbAsync())
        {
            db.AppSettings.Add(new SettingRow
            {
                Key = ClientDirectoryProvisioner.SecretRow, Value = Service<SecretsIntegrations>().Ranger(SecretsIntegrations.Settings, ClientDirectoryProvisioner.SecretRow, Secret),
                UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "t"
            });
            await db.SaveChangesAsync();
        }

        var keys = await Service<CoffreTransfert>().ClesConnuesAsync(CancellationToken.None);

        Assert.That(keys, Does.Contain(SecretsIntegrations.Cle(SecretsIntegrations.Settings, ClientDirectoryProvisioner.SecretRow)));
    }

    // ------------------------------------------------------------------ texts

    [Test]
    public async Task Add_WhenATextCarriesANulCharacter_ShouldStoreTheRestOfTheRow()
    {
        var now = DateTimeOffset.UtcNow;
        var datacenter = await DatacenterAsync();
        var jobs = Service<IJobRepository>();
        await jobs.SaveAsync(new JobDto
        {
            Id = "job", Tool = ToolIds.Onboot, Title = "ti\0tle", DatacenterId = "dc", DatacenterName = "dc", RequestedBy = "u@example.com", StartedAt = now,
            State = JobState.Ok, Steps = [new JobStepDto { Label = "a\0b", State = JobState.Ok, Message = "x\0y" }]
        }, CancellationToken.None);
        await jobs.SaveStepOutputAsync("job", 0, ["line\0 1", "line 2"], CancellationToken.None);
        await jobs.AddStepEventAsync("job", new JobJournalEvent(0, now, default, "ev\0ent", null), CancellationToken.None);
        var notification = await Service<INotificationLog>().AddAsync(new NotificationDto { CreatedAt = now, Recipient = "a", Subject = "s\0", Body = "b\0", Error = "e\0" });
        await Service<IHealthRunRepository>().AddAsync(new HealthRunDto { StartedAt = now, RequestedBy = "u\0" },
            [new HealthSectionDto { Id = "dc", Name = "d\0c \\u0000", Error = "\\\0" }], CancellationToken.None);
        await Service<IHealthDecisionRepository>().AddAsync(new HealthDecisionDto { Check = "c", Category = "c", Title = "t\0", CreatedBy = "u", Comment = "c\0", CreatedAt = now, Items = ["i\0"] },
            CancellationToken.None);
        await Service<IEvacuationRepository>().AddAsync("dc", "node\0", 101, "node-2", "u\0", CancellationToken.None, [new EvacuatedDisk("scsi0", "ssd")],
            new EvacuatedIdentity("web\0", null));
        await Service<ITaskArchiveStore>().AddAsync(datacenter,
        [
            new TaskDto { Upid = "UPID:a", DatacenterId = "dc", DatacenterName = "dc", Node = "n", ExitStatus = "bad\0", State = TaskState.Error, StartedAt = now, Type = "qmstart", ProxmoxUser = "u" },
            new TaskDto { Upid = "UPID:b", DatacenterId = "dc", DatacenterName = "dc", Node = "n", ExitStatus = "OK", State = TaskState.Ok, StartedAt = now, Type = "qmstart", ProxmoxUser = "u" }
        ], CancellationToken.None);

        await using var db = await DbAsync();
        var sections = (await Service<IHealthRunRepository>().LoadLatestAsync(CancellationToken.None)).Single().Sections.Single();
        var output = await jobs.GetStepOutputAsync("job", 0, CancellationToken.None);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(notification, Is.Not.Null);
            Assert.That(output, Is.EqualTo(new[] { "line\uFFFD 1", "line 2" }));
            Assert.That(sections.Name, Is.EqualTo("d\uFFFDc \\u0000"));
            Assert.That(sections.Error, Is.EqualTo("\\\uFFFD"));
            Assert.That(await db.HealthDecisions.CountAsync(), Is.EqualTo(1));
            Assert.That(await db.Evacuations.CountAsync(), Is.EqualTo(1));
            Assert.That(await db.ArchivedTasks.CountAsync(), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task SetLastTestAsync_WhenAnEmojiIsAtTheLimit_ShouldStoreTheResult()
    {
        var store = Service<IIntegrationStore>();
        await store.SaveAsync(new IntegrationSettings { Type = IntegrationType.Smtp, Url = "smtp.example.test" }, CancellationToken.None);

        await store.SetLastTestAsync(IntegrationType.Smtp, DateTimeOffset.UtcNow, false, new string('x', 999) + "\U0001F600 failed", CancellationToken.None);

        Assert.That((await store.GetAsync(IntegrationType.Smtp, CancellationToken.None)).LastTestMessage, Is.EqualTo(new string('x', 999)));
    }

    // ------------------------------------------------------------------ two people at once

    [Test]
    public async Task PinHostKeyAsync_WhenAnotherConnectionPinnedFirst_ShouldKeepTheFirstKey()
    {
        await using (var db = await DbAsync())
        {
            db.ReverseProxies.Add(new ReverseProxyRow { Id = "haproxy", Name = "haproxy", Kind = "HaProxy", Address = "10.0.0.1" });
            db.NetworkFirewalls.Add(new NetworkFirewallRow { Id = "pf", Name = "pf", GatewayIp = "10.0.0.2", Kind = "PfSense", Mode = "Ssh", Address = "10.0.0.2" });
            await db.SaveChangesAsync();
        }

        var secrets = Service<SecretsIntegrations>();
        var proxies = await BeforeWriteContexts.CreateAsync(Contexts, "reverse_proxies", async () =>
        {
            await using var db = await DbAsync();
            await db.ReverseProxies.ExecuteUpdateAsync(s => s.SetProperty(p => p.HostKey, "first"));
        });
        var firewalls = await BeforeWriteContexts.CreateAsync(Contexts, "network_firewalls", async () =>
        {
            await using var db = await DbAsync();
            await db.NetworkFirewalls.ExecuteUpdateAsync(s => s.SetProperty(p => p.HostKey, "first"));
        });

        await new ReverseProxyStore(proxies, secrets, TimeProvider.System).PinHostKeyAsync("haproxy", "second", CancellationToken.None);
        await new NetworkAccessStore(firewalls, secrets, TimeProvider.System).PinHostKeyAsync("pf", "second", CancellationToken.None);

        await using var after = await DbAsync();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(proxies.Acted && firewalls.Acted, Is.True);
            Assert.That(await after.ReverseProxies.Select(p => p.HostKey).SingleAsync(), Is.EqualTo("first"));
            Assert.That(await after.NetworkFirewalls.Select(p => p.HostKey).SingleAsync(), Is.EqualTo("first"));
        });
    }

    [Test]
    public async Task UpdateProfileAsync_WhenTwoPeopleSaveAtOnce_ShouldGiveTwoVersions()
    {
        var store = Service<IFirewallProfileStore>();
        var profile = await store.CreateAsync(new FirewallProfileRequest { Name = "both" }, null, "a", CancellationToken.None);
        FirewallProfileDto? other = null;
        var contexts = await BeforeWriteContexts.CreateAsync(Contexts, "firewall_profiles", async () =>
            other = await store.UpdateAsync(profile.Key, new FirewallProfileRequest { Name = "both", Description = "other" }, "b", CancellationToken.None));

        var mine = await ActivatorUtilities.CreateInstance<FirewallProfileStore>(_Factory.Services, contexts)
            .UpdateAsync(profile.Key, new FirewallProfileRequest { Name = "both", Description = "mine" }, "a", CancellationToken.None);

        Assert.That(contexts.Acted, Is.True);
        Assert.That(mine!.Version, Is.GreaterThan(other!.Version));
    }

    [Test]
    public async Task SaveAsync_WhenNothingChanged_ShouldNotRewriteTheSteps()
    {
        var jobs = Service<IJobRepository>();
        // Finer than what PostgreSQL keeps (microsecond).
        var at = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234567);
        var job = new JobDto
        {
            Id = "job", Tool = ToolIds.Onboot, Title = "title", DatacenterId = "dc", DatacenterName = "dc", RequestedBy = "u@example.com", StartedAt = at, EndedAt = at,
            State = JobState.Ok, Steps = [new JobStepDto { Label = "a", State = JobState.Ok, StartedAt = at, EndedAt = at }]
        };
        await jobs.SaveAsync(job, CancellationToken.None);
        async Task<string> VersionsAsync()
        {
            await using var connection = new NpgsqlConnection(_Factory.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT (SELECT xmin::text FROM jobs WHERE id = 'job') || '/' || (SELECT xmin::text FROM job_steps WHERE job_id = 'job')", connection);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        var before = await VersionsAsync();
        await jobs.SaveAsync(job, CancellationToken.None);

        Assert.That(await VersionsAsync(), Is.EqualTo(before));
    }

    // ------------------------------------------------------------------ roles, Lab

    [Test]
    public async Task ImportPresetAsync_WhenTwoRolesTakeTheSameName_ShouldRenameOnlyTheFirst()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wilco-presets-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """{ "reglages": {}, "roles": { "OperateurClient": "Same", "SupportClient": "Same" } }""");
        try
        {
            await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SettingsPreset"] = path });
            using var client = factory.CreateClient();

            await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            Assert.That(await db.Roles.CountAsync(r => r.Name == "Same"), Is.EqualTo(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task RunScheduleAsync_WhenWilcoWasStoppedPastTheGracePeriod_ShouldGiveItFromTheExpiry()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var datacenter = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            await db.LaboSettings.ExecuteDeleteAsync();
            db.LaboSettings.Add(new LaboSettingsRow { DatacenterId = datacenter.Id });
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = "env", Name = "env", OwnerId = "u", DatacenterId = datacenter.Id, State = LaboState.Ready, CreatedAt = DateTimeOffset.UtcNow.AddDays(-60),
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(-30)
            });
            await db.SaveChangesAsync();
        }

        var labo = factory.Services.GetRequiredService<ILaboService>();
        await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);

        await using var after = await contexts.CreateDbContextAsync();
        var env = await after.LaboEnvironments.SingleOrDefaultAsync(e => e.Id == "env");
        Assert.That(env?.State, Is.EqualTo(LaboState.Expired));
        Assert.That(env!.ExpiresAt, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(5)), "suppression annoncée après le délai de grâce entier");
    }
}
